namespace UniversalHost.Models.Plotting;

public enum CurveMeasurementMode
{
    None,
    MouseCoordinates,
    NearestPoint,
    VerticalCursors,
    HorizontalCursors,
}

public sealed record CurveMeasurementReadout(
    string Title,
    string Target,
    string First,
    string Second,
    string DeltaX,
    string DeltaY)
{
    public static CurveMeasurementReadout Empty { get; } = new("", "", "", "", "", "");
    public bool HasTarget => Target.Length > 0;
    public bool HasSecond => Second.Length > 0;
    public bool HasDeltaX => DeltaX.Length > 0;
    public bool HasDeltaY => DeltaY.Length > 0;
}
