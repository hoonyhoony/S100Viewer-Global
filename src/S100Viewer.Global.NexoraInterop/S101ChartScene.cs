using System.Text.Json;

namespace S100Viewer.Global.NexoraInterop;

public readonly record struct GeoPoint(double LongitudeDegrees, double LatitudeDegrees);

public readonly record struct GeoBoundsSummary(
    double WestLongitudeDegrees,
    double SouthLatitudeDegrees,
    double EastLongitudeDegrees,
    double NorthLatitudeDegrees)
{
    public double CenterLongitudeDegrees => (WestLongitudeDegrees + EastLongitudeDegrees) * 0.5;
    public double CenterLatitudeDegrees => (SouthLatitudeDegrees + NorthLatitudeDegrees) * 0.5;
}

public enum S101GeometryStatus
{
    Resolved,
    NonSpatial,
    Unavailable,
    Unknown,
}

public sealed record S101FeatureAttribute(string Code, int Index, int Parent, string Value);

public sealed record S101GeometryPart(
    int SpatialRecordName,
    uint SpatialRecordId,
    string Role,
    int? ParentExterior,
    IReadOnlyList<GeoPoint> Coordinates);

public sealed record S101ChartObject(
    int CellIndex,
    string DatasetId,
    uint SourceFeatureId,
    uint FeatureId,
    string FeatureCode,
    IReadOnlyList<S101FeatureAttribute> Attributes,
    S101GeometryStatus GeometryStatus,
    IReadOnlyList<S101GeometryPart> Parts)
{
    public string? FeatureName =>
        Attributes.FirstOrDefault(a => string.Equals(a.Code, "featureName", StringComparison.Ordinal))?.Value;
}

public sealed record S101CellSummary(
    int CellIndex,
    string DatasetId,
    uint MinimumDisplayScale);

public sealed record S101CommittedCellInfo(
    string DatasetId,
    uint Edition,
    uint Updates,
    uint OptimumDisplayScale);

public sealed record S101PreparedCacheDiagnostics(
    int MemoryHits,
    int MemoryMisses,
    int DiskHits,
    int DiskMisses,
    int Entries,
    long Bytes,
    long LimitBytes,
    int Evictions,
    int PortrayalDiskHits,
    int PortrayalLuaHits,
    int PortrayalCompiledHits,
    double AuthorizationMs,
    double CatalogueMs,
    double CacheLookupMs,
    double DiskSaveMs,
    double PortrayalPrepareMs,
    double PortrayalLuaMs,
    double PortrayalRendererMs);

public sealed record S101CellTimingInfo(
    string DatasetId,
    string ModelSource,
    string CompiledSource,
    bool PreparedCacheHit,
    double ModelMs,
    double LuaMs,
    double CompileMs,
    long ModelUnprotectUs,
    long CompiledUnprotectUs);

public sealed record S101SceneDiagnostics(
    int CandidateCount,
    bool CellLimitApplied,
    int ExcludedBaseCells,
    int WithheldUpdateChains,
    int SkippedCells,
    IReadOnlyList<string> SkippedReasons,
    IReadOnlyList<S101CommittedCellInfo>? CommittedCells = null,
    S101PreparedCacheDiagnostics? Cache = null,
    IReadOnlyList<S101CellTimingInfo>? CellTimings = null,
    string RenderBackend = "")
{
    public static S101SceneDiagnostics Parse(string? sceneInfoJson)
    {
        if (string.IsNullOrWhiteSpace(sceneInfoJson))
            return new S101SceneDiagnostics(0, false, 0, 0, 0, Array.Empty<string>(),
                Array.Empty<S101CommittedCellInfo>(), null, Array.Empty<S101CellTimingInfo>(), "");

        using JsonDocument doc = JsonDocument.Parse(sceneInfoJson);
        JsonElement root = doc.RootElement;

        int candidateCount = ReadInt(root, "candidate_count");
        bool limitApplied = root.TryGetProperty("cell_limit_applied", out JsonElement la) && la.ValueKind == JsonValueKind.True;
        int excludedBase = ReadCountOrArrayLength(root, "excluded_base_cells");
        int withheldUpdates = ReadCountOrArrayLength(root, "withheld_update_chains");
        int skippedCells = ReadCountOrArrayLength(root, "skipped_cells");
        string renderBackend = root.TryGetProperty("render_backend", out JsonElement rb) && rb.ValueKind == JsonValueKind.String
            ? rb.GetString() ?? ""
            : "";

        var reasons = new List<string>();
        if (root.TryGetProperty("skipped_reasons", out JsonElement sr) && sr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in sr.EnumerateArray())
            {
                string? text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                    reasons.Add(text);
            }
        }

        var committedCells = new List<S101CommittedCellInfo>();
        if (root.TryGetProperty("cells", out JsonElement cellsEl) && cellsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement cellEl in cellsEl.EnumerateArray())
            {
                string id = ReadString(cellEl, "cell");
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                committedCells.Add(new S101CommittedCellInfo(
                    id,
                    (uint)Math.Max(0, ReadInt(cellEl, "edition")),
                    (uint)Math.Max(0, ReadInt(cellEl, "updates")),
                    (uint)Math.Max(0, ReadInt(cellEl, "optimum_display_scale"))));
            }
        }

        S101PreparedCacheDiagnostics? cacheDiag = null;
        if (root.TryGetProperty("prepared_cache", out JsonElement pcEl) && pcEl.ValueKind == JsonValueKind.Object)
        {
            JsonElement tEl = root.TryGetProperty("timing_ms", out JsonElement tm) && tm.ValueKind == JsonValueKind.Object
                ? tm
                : default;
            cacheDiag = new S101PreparedCacheDiagnostics(
                MemoryHits: ReadInt(pcEl, "hits"),
                MemoryMisses: ReadInt(pcEl, "misses"),
                DiskHits: ReadInt(pcEl, "disk_hits"),
                DiskMisses: ReadInt(pcEl, "disk_misses"),
                Entries: ReadInt(pcEl, "entries"),
                Bytes: ReadLong(pcEl, "bytes"),
                LimitBytes: ReadLong(pcEl, "limit_bytes"),
                Evictions: ReadInt(pcEl, "evictions"),
                PortrayalDiskHits: ReadInt(root, "portrayal_disk_cache_hits"),
                PortrayalLuaHits: ReadInt(root, "portrayal_lua_cache_hits"),
                PortrayalCompiledHits: ReadInt(root, "portrayal_compiled_cache_hits"),
                AuthorizationMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "authorization") : 0,
                CatalogueMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "catalogue") : 0,
                CacheLookupMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "cache_lookup") : 0,
                DiskSaveMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "disk_save") : 0,
                PortrayalPrepareMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "portrayal_prepare") : 0,
                PortrayalLuaMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "portrayal_lua") : 0,
                PortrayalRendererMs: tEl.ValueKind == JsonValueKind.Object ? ReadDouble(tEl, "portrayal_renderer") : 0);
        }

        var cellTimings = new List<S101CellTimingInfo>();
        if (root.TryGetProperty("cell_timing_ms", out JsonElement ctEl) && ctEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in ctEl.EnumerateArray())
            {
                string id = ReadString(item, "cell");
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                bool hit = item.TryGetProperty("prepared_cache_hit", out JsonElement h) && h.ValueKind == JsonValueKind.True;
                cellTimings.Add(new S101CellTimingInfo(
                    DatasetId: id,
                    ModelSource: ReadString(item, "model_source"),
                    CompiledSource: ReadString(item, "compiled_source"),
                    PreparedCacheHit: hit,
                    ModelMs: ReadDouble(item, "model"),
                    LuaMs: ReadDouble(item, "lua"),
                    CompileMs: ReadDouble(item, "compile"),
                    ModelUnprotectUs: ReadLong(item, "model_unprotect_us"),
                    CompiledUnprotectUs: ReadLong(item, "compiled_unprotect_us")));
            }
        }

        return new S101SceneDiagnostics(
            candidateCount,
            limitApplied,
            excludedBase,
            withheldUpdates,
            skippedCells,
            reasons,
            committedCells,
            cacheDiag,
            cellTimings,
            renderBackend);
    }

    private static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number ? el.GetInt32() : 0;

    private static long ReadLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number ? el.GetInt64() : 0;

    private static double ReadDouble(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number ? el.GetDouble() : 0;

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    private static int ReadCountOrArrayLength(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement el))
            return 0;
        return el.ValueKind switch
        {
            JsonValueKind.Number => el.GetInt32(),
            JsonValueKind.Array => el.GetArrayLength(),
            _ => 0,
        };
    }
}

public sealed record S101ChartScene(
    string Schema,
    string Coverage,
    int UnresolvedGeometryCount,
    IReadOnlyList<S101CellSummary> Cells,
    IReadOnlyList<S101ChartObject> Objects,
    GeoBoundsSummary? Bounds)
{
    public int ResolvedCount => Objects.Count(o => o.GeometryStatus == S101GeometryStatus.Resolved);
    public int NonSpatialCount => Objects.Count(o => o.GeometryStatus == S101GeometryStatus.NonSpatial);
    public int UnavailableCount => Objects.Count(o => o.GeometryStatus == S101GeometryStatus.Unavailable);

    public IEnumerable<S101ChartObject> Coastlines =>
        Objects.Where(o => o.GeometryStatus == S101GeometryStatus.Resolved &&
            string.Equals(o.FeatureCode, "Coastline", StringComparison.Ordinal));

    public IEnumerable<S101ChartObject> Buoys =>
        Objects.Where(o => o.GeometryStatus == S101GeometryStatus.Resolved &&
            o.FeatureCode.Contains("Buoy", StringComparison.Ordinal));
}

public sealed record S101ParseStats(
    int RawObjectCount,
    int DedupedObjectCount,
    int DuplicateObjectCount,
    int DataCoverageCount,
    double ParseMilliseconds);

public static class S101ChartQueryParser
{
    public const string ExpectedSchema = "nexora.chart-query/1";

    public static S101ChartScene Parse(string json) => ParseMerged(new[] { json });

    public static S101ChartScene ParseMerged(IReadOnlyList<string> jsonPages)
        => ParseMergedWithStats(jsonPages, out _);

    public static S101ChartScene ParseMergedWithStats(IReadOnlyList<string> jsonPages, out S101ParseStats stats)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (jsonPages.Count == 0)
            throw new ArgumentException("JSON 페이지가 비어 있습니다.", nameof(jsonPages));

        string schema = ExpectedSchema;
        string coverage = "unknown";
        int unresolvedCount = 0;
        int rawObjectCount = 0;
        int duplicateCount = 0;
        var cellMap = new Dictionary<string, S101CellSummary>(StringComparer.Ordinal);
        var objectMap = new Dictionary<(string DatasetId, uint SourceFeatureId), S101ChartObject>();

        double minLon = double.PositiveInfinity;
        double minLat = double.PositiveInfinity;
        double maxLon = double.NegativeInfinity;
        double maxLat = double.NegativeInfinity;
        bool hasAnyCoord = false;

        foreach (string json in jsonPages)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            schema = root.TryGetProperty("schema", out JsonElement schemaEl)
                ? schemaEl.GetString() ?? ""
                : "";
            if (!string.Equals(schema, ExpectedSchema, StringComparison.Ordinal))
                throw new InvalidDataException($"지원하지 않는 조회 스키마입니다: '{schema}'");

            coverage = root.TryGetProperty("coverage", out JsonElement covEl)
                ? covEl.GetString() ?? "unknown"
                : "unknown";
            if (root.TryGetProperty("unresolved_geometry_count", out JsonElement unresEl))
                unresolvedCount += unresEl.GetInt32();

            if (root.TryGetProperty("cells", out JsonElement cellsEl) && cellsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement cellEl in cellsEl.EnumerateArray())
                {
                    int cellIndex = cellEl.TryGetProperty("cell_index", out JsonElement ci) ? ci.GetInt32() : 0;
                    string datasetId = cellEl.TryGetProperty("dataset_id", out JsonElement di) ? di.GetString() ?? "" : "";
                    uint minScale = cellEl.TryGetProperty("minimum_display_scale", out JsonElement ms) && ms.ValueKind == JsonValueKind.Number
                        ? ms.GetUInt32()
                        : 0;
                    cellMap.TryAdd(datasetId, new S101CellSummary(cellIndex, datasetId, minScale));
                }
            }

            if (root.TryGetProperty("objects", out JsonElement objectsEl) && objectsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement objEl in objectsEl.EnumerateArray())
                {
                    int cellIndex = objEl.TryGetProperty("cell_index", out JsonElement ci) ? ci.GetInt32() : 0;
                    string datasetId = objEl.TryGetProperty("dataset_id", out JsonElement di) ? di.GetString() ?? "" : "";
                    uint sourceFeatureId = objEl.TryGetProperty("source_feature_id", out JsonElement sfi) ? sfi.GetUInt32() : 0;

                    rawObjectCount++;
                    var key = (datasetId, sourceFeatureId);
                    if (objectMap.ContainsKey(key))
                    {
                        duplicateCount++;
                        continue;
                    }

                    uint featureId = 0;
                    string featureCode = "";
                    var attributes = new List<S101FeatureAttribute>();
                    if (objEl.TryGetProperty("feature", out JsonElement featEl) && featEl.ValueKind == JsonValueKind.Object)
                    {
                        if (featEl.TryGetProperty("feature_id", out JsonElement fi))
                            featureId = fi.GetUInt32();
                        if (featEl.TryGetProperty("code", out JsonElement fc))
                            featureCode = fc.GetString() ?? "";
                        if (featEl.TryGetProperty("attributes", out JsonElement attrsEl) && attrsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement attrEl in attrsEl.EnumerateArray())
                            {
                                string aCode = attrEl.TryGetProperty("code", out JsonElement ac) ? ac.GetString() ?? "" : "";
                                int aIdx = attrEl.TryGetProperty("index", out JsonElement ai) ? ai.GetInt32() : 0;
                                int aParent = attrEl.TryGetProperty("parent", out JsonElement ap) ? ap.GetInt32() : 0;
                                string aVal = attrEl.TryGetProperty("value", out JsonElement av) ? av.GetString() ?? "" : "";
                                attributes.Add(new S101FeatureAttribute(aCode, aIdx, aParent, aVal));
                            }
                        }
                    }

                    string statusStr = objEl.TryGetProperty("geometry_status", out JsonElement gsEl)
                        ? gsEl.GetString() ?? ""
                        : "";
                    S101GeometryStatus status = statusStr switch
                    {
                        "resolved" => S101GeometryStatus.Resolved,
                        "nonspatial" => S101GeometryStatus.NonSpatial,
                        "unavailable" => S101GeometryStatus.Unavailable,
                        _ => S101GeometryStatus.Unknown,
                    };

                    var parts = new List<S101GeometryPart>();
                    if (objEl.TryGetProperty("parts", out JsonElement partsEl) && partsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement partEl in partsEl.EnumerateArray())
                        {
                            int srName = partEl.TryGetProperty("spatial_record_name", out JsonElement srn) ? srn.GetInt32() : 0;
                            uint srId = partEl.TryGetProperty("spatial_record_id", out JsonElement sri) ? sri.GetUInt32() : 0;
                            string role = partEl.TryGetProperty("role", out JsonElement rl) ? rl.GetString() ?? "" : "";
                            int? parentExt = partEl.TryGetProperty("parent_exterior", out JsonElement pe) && pe.ValueKind == JsonValueKind.Number
                                ? pe.GetInt32()
                                : null;

                            var coords = new List<GeoPoint>();
                            if (partEl.TryGetProperty("coordinates", out JsonElement coordsEl) && coordsEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (JsonElement ptEl in coordsEl.EnumerateArray())
                                {
                                    if (ptEl.ValueKind == JsonValueKind.Array && ptEl.GetArrayLength() >= 2)
                                    {
                                        double lon = ptEl[0].GetDouble();
                                        double lat = ptEl[1].GetDouble();
                                        coords.Add(new GeoPoint(lon, lat));
                                        hasAnyCoord = true;
                                        if (lon < minLon) minLon = lon;
                                        if (lon > maxLon) maxLon = lon;
                                        if (lat < minLat) minLat = lat;
                                        if (lat > maxLat) maxLat = lat;
                                    }
                                }
                            }

                            parts.Add(new S101GeometryPart(srName, srId, role, parentExt, coords));
                        }
                    }

                    objectMap[key] = new S101ChartObject(
                        cellIndex, datasetId, sourceFeatureId, featureId, featureCode, attributes, status, parts);
                }
            }
        }

        return FinishScene(schema, coverage, unresolvedCount, cellMap, objectMap, hasAnyCoord, minLon, minLat, maxLon, maxLat, rawObjectCount, duplicateCount, sw, out stats);
    }

    public static S101ChartScene ParseCoverageAndBuoysFromUtf8(IReadOnlyList<byte[]> utf8Pages, out S101ParseStats stats)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (utf8Pages.Count == 0)
            throw new ArgumentException("UTF-8 JSON 페이지가 비어 있습니다.", nameof(utf8Pages));

        string schema = ExpectedSchema;
        string coverage = "unknown";
        int unresolvedCount = 0;
        int rawObjectCount = 0;
        int duplicateCount = 0;
        var cellMap = new Dictionary<string, S101CellSummary>(StringComparer.Ordinal);
        var objectMap = new Dictionary<(string DatasetId, uint SourceFeatureId), S101ChartObject>();

        double minLon = double.PositiveInfinity;
        double minLat = double.PositiveInfinity;
        double maxLon = double.NegativeInfinity;
        double maxLat = double.NegativeInfinity;
        bool hasAnyCoord = false;

        foreach (byte[] page in utf8Pages)
        {
            ReadOnlySpan<byte> span = page;
            var reader = new Utf8JsonReader(span);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new InvalidDataException("유효한 JSON 객체 루트가 아닙니다.");

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                if (reader.ValueTextEquals("schema"u8))
                {
                    reader.Read();
                    schema = reader.GetString() ?? "";
                    if (!string.Equals(schema, ExpectedSchema, StringComparison.Ordinal))
                        throw new InvalidDataException($"지원하지 않는 조회 스키마입니다: '{schema}'");
                }
                else if (reader.ValueTextEquals("coverage"u8))
                {
                    reader.Read();
                    coverage = reader.GetString() ?? "unknown";
                }
                else if (reader.ValueTextEquals("unresolved_geometry_count"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.Number)
                        unresolvedCount += reader.GetInt32();
                }
                else if (reader.ValueTextEquals("cells"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        using JsonDocument cellsDoc = JsonDocument.ParseValue(ref reader);
                        ParseCellsArray(cellsDoc.RootElement, cellMap);
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                else if (reader.ValueTextEquals("objects"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            if (reader.TokenType != JsonTokenType.StartObject)
                            {
                                reader.Skip();
                                continue;
                            }

                            long start = reader.TokenStartIndex;
                            reader.Skip();
                            long end = reader.BytesConsumed;
                            rawObjectCount++;

                            ReadOnlySpan<byte> objSpan = span.Slice((int)start, (int)(end - start));
                            if (objSpan.IndexOf("\"DataCoverage\""u8) < 0 && objSpan.IndexOf("Buoy"u8) < 0)
                                continue;

                            using JsonDocument objDoc = JsonDocument.Parse(objSpan.ToArray());
                            if (!TryParseSingleObject(
                                objDoc.RootElement,
                                objectMap,
                                ref duplicateCount,
                                ref hasAnyCoord,
                                ref minLon,
                                ref minLat,
                                ref maxLon,
                                ref maxLat,
                                out S101ChartObject? parsed))
                            {
                                continue;
                            }

                            if (!string.Equals(parsed.FeatureCode, "DataCoverage", StringComparison.Ordinal) &&
                                !parsed.FeatureCode.Contains("Buoy", StringComparison.Ordinal))
                            {
                                objectMap.Remove((parsed.DatasetId, parsed.SourceFeatureId));
                            }
                        }
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }
        }

        return FinishScene(schema, coverage, unresolvedCount, cellMap, objectMap, hasAnyCoord, minLon, minLat, maxLon, maxLat, rawObjectCount, duplicateCount, sw, out stats);
    }

    private static void ParseCellsArray(JsonElement cellsEl, Dictionary<string, S101CellSummary> cellMap)
    {
        foreach (JsonElement cellEl in cellsEl.EnumerateArray())
        {
            int cellIndex = cellEl.TryGetProperty("cell_index", out JsonElement ci) ? ci.GetInt32() : 0;
            string datasetId = cellEl.TryGetProperty("dataset_id", out JsonElement di) ? di.GetString() ?? "" : "";
            uint minScale = cellEl.TryGetProperty("minimum_display_scale", out JsonElement ms) && ms.ValueKind == JsonValueKind.Number
                ? ms.GetUInt32()
                : 0;
            cellMap.TryAdd(datasetId, new S101CellSummary(cellIndex, datasetId, minScale));
        }
    }

    private static bool TryParseSingleObject(
        JsonElement objEl,
        Dictionary<(string DatasetId, uint SourceFeatureId), S101ChartObject> objectMap,
        ref int duplicateCount,
        ref bool hasAnyCoord,
        ref double minLon,
        ref double minLat,
        ref double maxLon,
        ref double maxLat,
        out S101ChartObject parsed)
    {
        int cellIndex = objEl.TryGetProperty("cell_index", out JsonElement ci) ? ci.GetInt32() : 0;
        string datasetId = objEl.TryGetProperty("dataset_id", out JsonElement di) ? di.GetString() ?? "" : "";
        uint sourceFeatureId = objEl.TryGetProperty("source_feature_id", out JsonElement sfi) ? sfi.GetUInt32() : 0;

        var key = (datasetId, sourceFeatureId);
        if (objectMap.ContainsKey(key))
        {
            duplicateCount++;
            parsed = null!;
            return false;
        }

        uint featureId = 0;
        string featureCode = "";
        var attributes = new List<S101FeatureAttribute>();
        if (objEl.TryGetProperty("feature", out JsonElement featEl) && featEl.ValueKind == JsonValueKind.Object)
        {
            if (featEl.TryGetProperty("feature_id", out JsonElement fi))
                featureId = fi.GetUInt32();
            if (featEl.TryGetProperty("code", out JsonElement fc))
                featureCode = fc.GetString() ?? "";
            if (featEl.TryGetProperty("attributes", out JsonElement attrsEl) && attrsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement attrEl in attrsEl.EnumerateArray())
                {
                    string aCode = attrEl.TryGetProperty("code", out JsonElement ac) ? ac.GetString() ?? "" : "";
                    int aIdx = attrEl.TryGetProperty("index", out JsonElement ai) ? ai.GetInt32() : 0;
                    int aParent = attrEl.TryGetProperty("parent", out JsonElement ap) ? ap.GetInt32() : 0;
                    string aVal = attrEl.TryGetProperty("value", out JsonElement av) ? av.GetString() ?? "" : "";
                    attributes.Add(new S101FeatureAttribute(aCode, aIdx, aParent, aVal));
                }
            }
        }

        string statusStr = objEl.TryGetProperty("geometry_status", out JsonElement gsEl)
            ? gsEl.GetString() ?? ""
            : "";
        S101GeometryStatus status = statusStr switch
        {
            "resolved" => S101GeometryStatus.Resolved,
            "nonspatial" => S101GeometryStatus.NonSpatial,
            "unavailable" => S101GeometryStatus.Unavailable,
            _ => S101GeometryStatus.Unknown,
        };

        var parts = new List<S101GeometryPart>();
        if (objEl.TryGetProperty("parts", out JsonElement partsEl) && partsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement partEl in partsEl.EnumerateArray())
            {
                int srName = partEl.TryGetProperty("spatial_record_name", out JsonElement srn) ? srn.GetInt32() : 0;
                uint srId = partEl.TryGetProperty("spatial_record_id", out JsonElement sri) ? sri.GetUInt32() : 0;
                string role = partEl.TryGetProperty("role", out JsonElement rl) ? rl.GetString() ?? "" : "";
                int? parentExt = partEl.TryGetProperty("parent_exterior", out JsonElement pe) && pe.ValueKind == JsonValueKind.Number
                    ? pe.GetInt32()
                    : null;

                var coords = new List<GeoPoint>();
                if (partEl.TryGetProperty("coordinates", out JsonElement coordsEl) && coordsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement ptEl in coordsEl.EnumerateArray())
                    {
                        if (ptEl.ValueKind == JsonValueKind.Array && ptEl.GetArrayLength() >= 2)
                        {
                            double lon = ptEl[0].GetDouble();
                            double lat = ptEl[1].GetDouble();
                            coords.Add(new GeoPoint(lon, lat));
                            hasAnyCoord = true;
                            if (lon < minLon) minLon = lon;
                            if (lon > maxLon) maxLon = lon;
                            if (lat < minLat) minLat = lat;
                            if (lat > maxLat) maxLat = lat;
                        }
                    }
                }

                parts.Add(new S101GeometryPart(srName, srId, role, parentExt, coords));
            }
        }

        parsed = new S101ChartObject(
            cellIndex, datasetId, sourceFeatureId, featureId, featureCode, attributes, status, parts);
        objectMap[key] = parsed;
        return true;
    }

    private static S101ChartScene FinishScene(
        string schema,
        string coverage,
        int unresolvedCount,
        Dictionary<string, S101CellSummary> cellMap,
        Dictionary<(string DatasetId, uint SourceFeatureId), S101ChartObject> objectMap,
        bool hasAnyCoord,
        double minLon,
        double minLat,
        double maxLon,
        double maxLat,
        int rawObjectCount,
        int duplicateCount,
        System.Diagnostics.Stopwatch sw,
        out S101ParseStats stats)
    {
        sw.Stop();
        GeoBoundsSummary? bounds = hasAnyCoord
            ? new GeoBoundsSummary(minLon, minLat, maxLon, maxLat)
            : null;
        var scene = new S101ChartScene(
            schema,
            coverage,
            unresolvedCount,
            cellMap.Values.OrderBy(c => c.CellIndex).ToList(),
            objectMap.Values.ToList(),
            bounds);
        int covCount = scene.Objects.Count(o => string.Equals(o.FeatureCode, "DataCoverage", StringComparison.Ordinal));
        stats = new S101ParseStats(rawObjectCount, scene.Objects.Count, duplicateCount, covCount, sw.Elapsed.TotalMilliseconds);
        return scene;
    }
}
