namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private void StartDynamicIsland()
    {
        try
        {
            var island = new DynamicIsland.DynamicIslandController(
                _settings.ResolveDynamicIsland(),
                _context,
                _store.DataDirectory,
                hwnd => hwnd == Handle ||
                    hwnd == _desktopRoot ||
                    _groups.Any(g => g.Handle == hwnd) ||
                    _desktopLayers.Any(l => l.Handle == hwnd));
            _dynamicIsland = island;
            _ = InitializeDynamicIslandAsync(island);
        }
        catch (Exception error)
        {
            AppLog.Write("ERROR", "灵动岛内核初始化失败，桌面分组功能继续正常运行。", error);
        }
    }

    private static async Task InitializeDynamicIslandAsync(DynamicIsland.DynamicIslandController island)
    {
        try
        {
            await island.StartAsync();
        }
        catch (Exception error)
        {
            AppLog.Write("ERROR", "灵动岛启动异常。", error);
        }
    }
}
