using Google.Protobuf.Collections;
using Microsoft.Extensions.Options;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Kairos.Api.Configuration;
using Kairos.Api.Models;

namespace Kairos.Api.Services;

/// <summary>Port of backend/services/qdrant_service.py using the official Qdrant.Client gRPC SDK.</summary>
public sealed class QdrantService
{
    private readonly KairosSettings _settings;
    private readonly EmbeddingService _embeddings;
    private QdrantClient? _client;
    private uint? _vectorSize;

    public QdrantService(IOptions<KairosSettings> settings, EmbeddingService embeddings)
    {
        _settings = settings.Value;
        _embeddings = embeddings;
    }

    private QdrantClient Client()
    {
        if (_client is not null) return _client;

        var uri = new Uri(_settings.QdrantUrl);
        _client = new QdrantClient(
            host: uri.Host,
            port: _settings.QdrantGrpcPort,
            https: uri.Scheme == "https",
            apiKey: string.IsNullOrWhiteSpace(_settings.QdrantApiKey) ? null : _settings.QdrantApiKey);
        return _client;
    }

    public async Task EnsureCollectionAsync()
    {
        var client = Client();
        _vectorSize ??= (uint)await _embeddings.EmbeddingDimAsync();

        var collections = await client.ListCollectionsAsync();
        if (collections.Contains(_settings.QdrantCollection)) return;

        await client.CreateCollectionAsync(
            _settings.QdrantCollection,
            new VectorParams { Size = _vectorSize.Value, Distance = Distance.Cosine });
    }

    public async Task<List<string>> UpsertDocumentsAsync(IReadOnlyList<UpsertDocument> documents)
    {
        if (documents.Count == 0) return new List<string>();

        await EnsureCollectionAsync();
        var vectors = await _embeddings.EmbedTextsAsync(documents.Select(d => d.Text).ToList());

        var idsOut = new List<string>(documents.Count);
        var points = new List<PointStruct>(documents.Count);

        for (var i = 0; i < documents.Count; i++)
        {
            var doc = documents[i];
            var id = string.IsNullOrWhiteSpace(doc.Id) ? Guid.NewGuid().ToString() : doc.Id!;
            idsOut.Add(id);

            var point = new PointStruct
            {
                Id = new PointId { Uuid = id },
                Vectors = vectors[i],
            };
            foreach (var (key, value) in doc.Payload)
            {
                var v = ToQdrantValue(value);
                if (v is not null) point.Payload[key] = v;
            }
            point.Payload["text"] = doc.Text;

            points.Add(point);
        }

        await Client().UpsertAsync(_settings.QdrantCollection, points);
        return idsOut;
    }

    public async Task<List<VectorHit>> SearchAsync(float[] vector, int limit)
    {
        await EnsureCollectionAsync();

        var results = await Client().SearchAsync(
            _settings.QdrantCollection,
            vector,
            limit: (ulong)Math.Max(1, limit),
            payloadSelector: true);

        var hits = new List<VectorHit>(results.Count);
        foreach (var r in results)
        {
            var p = r.Payload;
            var lineStart = GetLong(p, "line_start");
            hits.Add(new VectorHit
            {
                Id = PointIdToString(r.Id),
                Score = r.Score,
                Text = GetString(p, "text") ?? "",
                Timestamp = GetString(p, "timestamp"),
                Source = GetString(p, "source") ?? "unknown",
                Service = GetString(p, "service") ?? "",
                Severity = GetString(p, "severity"),
                ExternalId = GetString(p, "external_id"),
                FilePath = GetString(p, "file_path"),
                FunctionName = GetString(p, "function_name"),
                LineStart = lineStart,
                Line = lineStart,
                Link = GetString(p, "link") ?? "",
                FileName = GetString(p, "file_name"),
                Page = GetLong(p, "page"),
                CharStart = GetLong(p, "char_start"),
                CharEnd = GetLong(p, "char_end"),
            });
        }
        return hits;
    }

    private static string PointIdToString(PointId id) => !string.IsNullOrEmpty(id.Uuid) ? id.Uuid : id.Num.ToString();

    private static Value? ToQdrantValue(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b,
        int i => i,
        long l => l,
        double d => d,
        float f => (double)f,
        _ => value.ToString(),
    };

    private static string? GetString(MapField<string, Value> payload, string key)
    {
        if (!payload.TryGetValue(key, out var v)) return null;
        return v.KindCase switch
        {
            Value.KindOneofCase.StringValue => v.StringValue,
            Value.KindOneofCase.IntegerValue => v.IntegerValue.ToString(),
            Value.KindOneofCase.DoubleValue => v.DoubleValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Value.KindOneofCase.NullValue => null,
            _ => null,
        };
    }

    private static long? GetLong(MapField<string, Value> payload, string key)
    {
        if (!payload.TryGetValue(key, out var v)) return null;
        return v.KindCase switch
        {
            Value.KindOneofCase.IntegerValue => v.IntegerValue,
            Value.KindOneofCase.DoubleValue => (long)v.DoubleValue,
            Value.KindOneofCase.StringValue => long.TryParse(v.StringValue, out var parsed) ? parsed : null,
            _ => null,
        };
    }
}
