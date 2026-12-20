using System.Runtime.CompilerServices;

namespace Glimpseon.Tests;

internal static class TestEnvironment
{
    public static string Root { get; }

    static TestEnvironment()
    {
        Root = Path.Combine(Path.GetTempPath(), "glimpseon-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "data"));
        Directory.CreateDirectory(Path.Combine(Root, "config"));
        // 避免 Paths 初始化期告警回环
        File.WriteAllText(Path.Combine(Root, "record.json"), "{\"version\":\"1.0.0\",\"build_date\":\"test\"}");
    }

    // 先于 Paths 静态构造
    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("Glimpseon_PackageRoot", Root);
        Environment.SetEnvironmentVariable("Glimpseon_AppDir", Root);
    }
}
