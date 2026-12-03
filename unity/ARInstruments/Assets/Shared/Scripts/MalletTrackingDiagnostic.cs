// Module A -> B: lightweight per-frame tracking diagnostic for admin HUD.
public enum MalletTrackingMode : byte
{
    Lost = 0,
    Full = 1,
    Roi = 2,
    Oversize = 3
}

public struct MalletTrackingDiagnostic
{
    public int MalletId;
    public uint PixelCount;
    public MalletTrackingMode Mode;
    public double TimestampMs;
}
