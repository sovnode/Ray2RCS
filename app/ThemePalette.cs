namespace Ray2RCS;

public sealed class ThemePalette
{
    public bool IsLight { get; init; }
    public Color WindowBg { get; init; }
    public Color PanelBg { get; init; }
    public Color CardBg { get; init; }
    public Color InputBg { get; init; }
    public Color Border { get; init; }
    public Color TextPrimary { get; init; }
    public Color TextMuted { get; init; }
    public Color AccentBlue { get; init; }
    public Color AccentGreen { get; init; }
    public Color AccentAmber { get; init; }
    public Color PrimaryBtnBg { get; init; }
    public Color PrimaryBtnText { get; init; }
    public Color CanvasBg { get; init; }
    public uint CanvasBgArgb { get; init; }
    public Color GridLine { get; init; }
    public Color OriginLabel { get; init; }
    public Color BadgeBg { get; init; }

    public static readonly ThemePalette Dark = new()
    {
        IsLight = false,
        WindowBg = Color.FromArgb(20, 23, 28),
        PanelBg = Color.FromArgb(28, 32, 39),
        CardBg = Color.FromArgb(36, 41, 50),
        InputBg = Color.FromArgb(36, 41, 50),
        Border = Color.FromArgb(58, 66, 80),
        TextPrimary = Color.FromArgb(236, 240, 246),
        TextMuted = Color.FromArgb(158, 168, 184),
        AccentBlue = Color.FromArgb(56, 189, 248),
        AccentGreen = Color.FromArgb(34, 197, 94),
        AccentAmber = Color.FromArgb(251, 191, 36),
        PrimaryBtnBg = Color.FromArgb(22, 163, 74),
        PrimaryBtnText = Color.White,
        CanvasBg = Color.FromArgb(16, 19, 24),
        CanvasBgArgb = 0xFF101318u,
        GridLine = Color.FromArgb(52, 148, 163, 184),
        OriginLabel = Color.White,
        BadgeBg = Color.FromArgb(205, 15, 23, 42)
    };

    public static readonly ThemePalette Light = new()
    {
        IsLight = true,
        WindowBg = Color.FromArgb(241, 245, 249),
        PanelBg = Color.FromArgb(255, 255, 255),
        CardBg = Color.FromArgb(248, 250, 252),
        InputBg = Color.FromArgb(255, 255, 255),
        Border = Color.FromArgb(203, 213, 225),
        TextPrimary = Color.FromArgb(15, 23, 42),
        TextMuted = Color.FromArgb(71, 85, 105),
        AccentBlue = Color.FromArgb(2, 132, 199),
        AccentGreen = Color.FromArgb(21, 128, 61),
        AccentAmber = Color.FromArgb(180, 83, 9),
        PrimaryBtnBg = Color.FromArgb(22, 163, 74),
        PrimaryBtnText = Color.White,
        CanvasBg = Color.FromArgb(248, 250, 252),
        CanvasBgArgb = 0xFFF8FAFCu,
        GridLine = Color.FromArgb(75, 100, 116, 139),
        OriginLabel = Color.FromArgb(15, 23, 42),
        BadgeBg = Color.FromArgb(228, 255, 255, 255)
    };
}
