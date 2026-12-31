namespace GitX.Client;

public readonly record struct ToolWindowBounds(int X, int Y, int Width, int Height, int MinWidth, int MinHeight);

public static class ToolWindowGeometry
{
    private const int CascadeStep = 28;
    private const int CascadeSlots = 6;

    public static ToolWindowBounds ComputeInitialBounds(
        int desiredWidth,
        int desiredHeight,
        int minWidth,
        int minHeight,
        int workAreaX,
        int workAreaY,
        int workAreaWidth,
        int workAreaHeight,
        int cascadeIndex = 0)
    {
        int safeWorkW = Math.Max(320, workAreaWidth);
        int safeWorkH = Math.Max(240, workAreaHeight);

        int effectiveMinW = Math.Clamp(Math.Max(1, minWidth), 1, safeWorkW);
        int effectiveMinH = Math.Clamp(Math.Max(1, minHeight), 1, safeWorkH);

        int maxInitialW = Math.Max(effectiveMinW, (int)Math.Floor(safeWorkW * 0.92));
        int maxInitialH = Math.Max(effectiveMinH, (int)Math.Floor(safeWorkH * 0.92));

        int width = Math.Clamp(desiredWidth, effectiveMinW, maxInitialW);
        int height = Math.Clamp(desiredHeight, effectiveMinH, maxInitialH);

        int slot = ((cascadeIndex % CascadeSlots) + CascadeSlots) % CascadeSlots;
        int offset = slot * CascadeStep;

        int x = workAreaX + (safeWorkW - width) / 2 + offset;
        int y = workAreaY + (safeWorkH - height) / 2 + offset;

        int maxX = workAreaX + safeWorkW - width;
        int maxY = workAreaY + safeWorkH - height;

        x = Math.Clamp(x, workAreaX, Math.Max(workAreaX, maxX));
        y = Math.Clamp(y, workAreaY, Math.Max(workAreaY, maxY));

        return new ToolWindowBounds(x, y, width, height, effectiveMinW, effectiveMinH);
    }
}
