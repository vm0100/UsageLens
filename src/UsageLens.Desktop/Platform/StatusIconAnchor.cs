namespace UsageLens.Desktop.Platform;

/// <summary>
/// 托盘图标在桌面逻辑坐标系（主屏左上角为原点，单位 DIP/pt）中的锚点信息。
/// </summary>
public readonly record struct StatusIconAnchor(
    double IconLeftPt,
    double IconWidthPt,
    double MenuBarBottomPt,
    double ScreenLeftPt,
    double ScreenWidthPt);
