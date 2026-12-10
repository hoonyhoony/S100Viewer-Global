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

public sealed record S101SceneDiagnostics(
    int CandidateCount,
    bool CellLimitApplied,
    int ExcludedBaseCells,
    int WithheldUpdateChains,
    int SkippedCells,
    IReadOnlyList<string> SkippedReasons)
{
    public static S101SceneDiagnostics Parse(string? sceneInfoJson)
    {
        if (string.IsNullOrWhiteSpace(sceneInfoJson))
            return new S101SceneDiagnostics(0, false, 0, 0, 0, Array.Empty<string>());

        using JsonDocument doc = JsonDocument.Parse(sceneInfoJson);
        JsonElement root = doc.RootElement;

        int candidateCount = root.TryGetProperty("candidate_count", out JsonElement cc) && cc.ValueKind == JsonValueKind.Number
            ? cc.GetInt32()
            : 0;
        bool limitApplied = root.TryGetProperty("cell_limit_applied", out JsonElement la) && la.ValueKind == JsonValueKind.True;
        int excludedBase = ReadCountOrArrayLength(root, "excluded_base_cells");
        int withheldUpdates = ReadCountOrArrayLength(root, "withheld_update_chains");
        int skippedCells = ReadCountOrArrayLength(root, "skipped_cells");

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

        return new S101SceneDiagnostics(candidateCount, limitApplied, excludedBase, withheldUpdates, skippedCells, reasons);
    }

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

public static class S101ChartQueryParser
{
    public const string ExpectedSchema = "nexora.chart-query/1";

    public static S101ChartScene Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string schema = root.TryGetProperty("schema", out JsonElement schemaEl)
            ? schemaEl.GetString() ?? ""
            : "";
        if (!string.Equals(schema, ExpectedSchema, StringComparison.Ordinal))
            throw new InvalidDataException($"지원하지 않는 조회 스키마입니다: '{schema}'");

        string coverage = root.TryGetProperty("coverage", out JsonElement covEl)
            ? covEl.GetString() ?? "unknown"
            : "unknown";
        int unresolvedCount = root.TryGetProperty("unresolved_geometry_count", out JsonElement unresEl)
            ? unresEl.GetInt32()
            : 0;

        var cells = new List<S101CellSummary>();
        if (root.TryGetProperty("cells", out JsonElement cellsEl) && cellsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement cellEl in cellsEl.EnumerateArray())
            {
                int cellIndex = cellEl.TryGetProperty("cell_index", out JsonElement ci) ? ci.GetInt32() : 0;
                string datasetId = cellEl.TryGetProperty("dataset_id", out JsonElement di) ? di.GetString() ?? "" : "";
                uint minScale = cellEl.TryGetProperty("minimum_display_scale", out JsonElement ms) && ms.ValueKind == JsonValueKind.Number
                    ? ms.GetUInt32()
                    : 0;
                cells.Add(new S101CellSummary(cellIndex, datasetId, minScale));
            }
        }

        double minLon = double.PositiveInfinity;
        double minLat = double.PositiveInfinity;
        double maxLon = double.NegativeInfinity;
        double maxLat = double.NegativeInfinity;
        bool hasAnyCoord = false;

        var objects = new List<S101ChartObject>();
        if (root.TryGetProperty("objects", out JsonElement objectsEl) && objectsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement objEl in objectsEl.EnumerateArray())
            {
                int cellIndex = objEl.TryGetProperty("cell_index", out JsonElement ci) ? ci.GetInt32() : 0;
                string datasetId = objEl.TryGetProperty("dataset_id", out JsonElement di) ? di.GetString() ?? "" : "";
                uint sourceFeatureId = objEl.TryGetProperty("source_feature_id", out JsonElement sfi) ? sfi.GetUInt32() : 0;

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

                objects.Add(new S101ChartObject(
                    cellIndex, datasetId, sourceFeatureId, featureId, featureCode, attributes, status, parts));
            }
        }

        GeoBoundsSummary? bounds = hasAnyCoord
            ? new GeoBoundsSummary(minLon, minLat, maxLon, maxLat)
            : null;

        return new S101ChartScene(schema, coverage, unresolvedCount, cells, objects, bounds);
    }
}
