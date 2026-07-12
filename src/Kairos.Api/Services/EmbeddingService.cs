using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Kairos.Api.Configuration;

namespace Kairos.Api.Services;

/// <summary>
/// Local ONNX embedding equivalent of backend/services/embedding_service.py (fastembed).
/// Downloads the ONNX export of sentence-transformers/all-MiniLM-L6-v2 from the same
/// Qdrant-maintained mirror that fastembed itself uses, caches it under FastembedCacheDir,
/// then runs WordPiece tokenization + ONNX inference + mean pooling + L2 normalization
/// (the standard sentence-transformers embedding pipeline). No API key required.
/// </summary>
public sealed class EmbeddingService : IAsyncDisposable
{
    private const string ModelUrl = "https://huggingface.co/Qdrant/all-MiniLM-L6-v2-onnx/resolve/main/model.onnx";
    private const string VocabUrl = "https://huggingface.co/Qdrant/all-MiniLM-L6-v2-onnx/resolve/main/vocab.txt";
    private const int MaxSequenceLength = 256;

    private readonly KairosSettings _settings;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    private InferenceSession? _session;
    private WordPieceTokenizer? _tokenizer;
    private int? _dim;

    public EmbeddingService(IOptions<KairosSettings> settings, IHttpClientFactory httpClientFactory)
    {
        _settings = settings.Value;
        _http = httpClientFactory.CreateClient("kairos-model-download");
        _http.Timeout = TimeSpan.FromMinutes(5);
    }

    private string CacheDir
    {
        get
        {
            var dir = string.IsNullOrWhiteSpace(_settings.FastembedCacheDir) ? "data/fastembed_cache" : _settings.FastembedCacheDir;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private string ModelPath => Path.Combine(CacheDir, "model.onnx");
    private string VocabPath => Path.Combine(CacheDir, "vocab.txt");

    private async Task EnsureModelAsync(bool forceRedownload = false)
    {
        if (_session is not null && !forceRedownload) return;

        await _initLock.WaitAsync();
        try
        {
            if (_session is not null && !forceRedownload) return;

            if (forceRedownload || !File.Exists(ModelPath) || !File.Exists(VocabPath))
            {
                await DownloadFileAsync(ModelUrl, ModelPath);
                await DownloadFileAsync(VocabUrl, VocabPath);
            }

            try
            {
                _session?.Dispose();
                _session = new InferenceSession(ModelPath);
                _tokenizer = new WordPieceTokenizer(VocabPath);
            }
            catch (Exception) when (!forceRedownload)
            {
                // Mirrors the Python _maybe_clear_corrupt_cache retry: an interrupted download
                // can leave a truncated/invalid model.onnx. Wipe the cache and retry once.
                _session?.Dispose();
                _session = null;
                TryDeleteCache();
                await EnsureModelAsync(forceRedownload: true);
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    private void TryDeleteCache()
    {
        try
        {
            if (File.Exists(ModelPath)) File.Delete(ModelPath);
            if (File.Exists(VocabPath)) File.Delete(VocabPath);
        }
        catch
        {
            // best-effort, mirrors ignore_errors=True in Python
        }
    }

    private async Task DownloadFileAsync(string url, string destPath)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var tmpPath = destPath + ".tmp";
        await using (var fs = File.Create(tmpPath))
        {
            await response.Content.CopyToAsync(fs);
        }
        File.Move(tmpPath, destPath, overwrite: true);
    }

    public async Task<List<float[]>> EmbedTextsAsync(IReadOnlyList<string> texts)
    {
        if (texts.Count == 0) return new List<float[]>();
        await EnsureModelAsync();

        return await Task.Run(() =>
        {
            var results = new List<float[]>(texts.Count);
            foreach (var text in texts)
                results.Add(EmbedOne(text));
            return results;
        });
    }

    public async Task<float[]> EmbedQueryAsync(string text)
    {
        var vecs = await EmbedTextsAsync(new[] { text });
        return vecs.Count > 0 ? vecs[0] : Array.Empty<float>();
    }

    public async Task<int> EmbeddingDimAsync()
    {
        if (_dim is not null) return _dim.Value;
        var vec = await EmbedQueryAsync("dimension probe");
        _dim = vec.Length;
        return _dim.Value;
    }

    private float[] EmbedOne(string text)
    {
        var (inputIds, attentionMask, tokenTypeIds) = _tokenizer!.Encode(text, MaxSequenceLength);
        var seqLen = inputIds.Length;

        var inputIdsTensor = new DenseTensor<long>(new[] { 1, seqLen });
        var attentionMaskTensor = new DenseTensor<long>(new[] { 1, seqLen });
        var tokenTypeIdsTensor = new DenseTensor<long>(new[] { 1, seqLen });

        for (var i = 0; i < seqLen; i++)
        {
            inputIdsTensor[0, i] = inputIds[i];
            attentionMaskTensor[0, i] = attentionMask[i];
            tokenTypeIdsTensor[0, i] = tokenTypeIds[i];
        }

        var inputNames = _session!.InputMetadata.Keys.ToHashSet();
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
            NamedOnnxValue.CreateFromTensor("attention_mask", attentionMaskTensor),
        };
        if (inputNames.Contains("token_type_ids"))
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", tokenTypeIdsTensor));

        using var outputs = _session.Run(inputs);
        // last_hidden_state: [1, seqLen, hidden]
        var lastHidden = outputs.First(o => o.Name is "last_hidden_state" or "token_embeddings").AsTensor<float>();
        var hidden = lastHidden.Dimensions[2];

        var pooled = new float[hidden];
        var maskSum = 0f;
        for (var t = 0; t < seqLen; t++)
        {
            var m = attentionMask[t];
            if (m == 0) continue;
            maskSum += m;
            for (var h = 0; h < hidden; h++)
                pooled[h] += lastHidden[0, t, h] * m;
        }
        if (maskSum <= 0) maskSum = 1;
        for (var h = 0; h < hidden; h++)
            pooled[h] /= maskSum;

        // L2 normalize, matching sentence-transformers' default output for this model.
        var norm = MathF.Sqrt(pooled.Sum(v => v * v));
        if (norm > 1e-12f)
            for (var h = 0; h < hidden; h++)
                pooled[h] /= norm;

        return pooled;
    }

    public ValueTask DisposeAsync()
    {
        _session?.Dispose();
        _initLock.Dispose();
        return ValueTask.CompletedTask;
    }
}
