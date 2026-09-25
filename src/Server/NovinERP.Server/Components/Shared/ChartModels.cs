namespace NovinERP.Server.Components.Shared;

public sealed record NPoint(string Label, decimal? Value, DateTime? Time = null);

/// <summary>یک سری نمودار. Type: bar | line | area | donut | pie | radialBar | scatter</summary>
public sealed record NSeries(string Name, IReadOnlyList<NPoint> Points, string Type = "bar", string? Color = null);

public sealed record NLine(double Y, string Label, string Color = "#dc2626", bool Dashed = true);
