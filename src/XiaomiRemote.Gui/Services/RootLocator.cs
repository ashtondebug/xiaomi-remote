using System.IO;
using XiaomiRemote.Core.Config;

namespace XiaomiRemote.Gui.Services;

/// <summary>
/// 定位配置文件，三级回退，保证“只下载一个 exe 也能用”：
/// 1) 仓库/发布包布局：从可执行目录向上找 dist\xiaomi-remote.exe，配置在根 config\config.json（缺失则创建默认）；
/// 2) ConfigLoader 标准搜索（当前目录 / 程序目录 / %APPDATA%\XiaomiRemote）；
/// 3) 都没有 → 在 %APPDATA%\XiaomiRemote\config.json 创建默认配置。
/// Root/CliPath 仅在仓库布局下非空；单 exe 独立运行时后台启停不依赖 CLI 进程（命名事件 + schtasks）。
/// </summary>
public static class RootLocator
{
    public sealed record RootPaths(string? Root, string ConfigPath);

    public static RootPaths? Find()
    {
        try
        {
            // 1) 仓库 / 发布包布局
            for (var dir = AppContext.BaseDirectory; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                var cli = Path.Combine(dir, "dist", "xiaomi-remote.exe");
                if (File.Exists(cli))
                {
                    var config = Path.Combine(dir, "config", "config.json");
                    if (!File.Exists(config))
                        ConfigLoader.Save(config, AppConfig.CreateDefault());
                    return new RootPaths(dir, config);
                }
            }

            var cwdCli = Path.Combine(Directory.GetCurrentDirectory(), "dist", "xiaomi-remote.exe");
            if (File.Exists(cwdCli))
            {
                var config = Path.Combine(Directory.GetCurrentDirectory(), "config", "config.json");
                if (!File.Exists(config))
                    ConfigLoader.Save(config, AppConfig.CreateDefault());
                return new RootPaths(Directory.GetCurrentDirectory(), config);
            }

            // 2) 标准搜索（含 %APPDATA%）
            var found = ConfigLoader.FindConfigPath();
            if (found is not null) return new RootPaths(null, found);

            // 3) 独立运行：创建默认配置
            var appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XiaomiRemote");
            Directory.CreateDirectory(appDataDir);
            var created = Path.Combine(appDataDir, "config.json");
            ConfigLoader.Save(created, AppConfig.CreateDefault());
            return new RootPaths(null, created);
        }
        catch
        {
            return null;
        }
    }
}
