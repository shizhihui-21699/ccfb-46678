using NpcDialogue.Core.Model;
using NpcDialogue.Core.Persona;

namespace NpcDialogue.Tests;

/// <summary>定位并加载 samples/MysteryDemo/Data 下的真实剧本，让测试守护 Demo 数据本身。</summary>
public static class DemoData
{
    public static string DataDir { get; } = FindDataDir();

    public static Scenario Scenario { get; } = LoadScenario();

    private static string FindDataDir()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Data"),
            Path.Combine(Directory.GetCurrentDirectory(), "samples", "MysteryDemo", "Data")
        };

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++)
        {
            candidates.Add(Path.Combine(dir.FullName, "samples", "MysteryDemo", "Data"));
            candidates.Add(Path.Combine(dir.FullName, "Data"));
            dir = dir.Parent;
        }

        var found = candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "scenario.json")));
        if (found is null)
            throw new DirectoryNotFoundException("测试找不到 samples/MysteryDemo/Data");
        return found;
    }

    private static Scenario LoadScenario()
    {
        var scenario = PersonaLoader.LoadScenario(Path.Combine(DataDir, "scenario.json"));
        var personas = PersonaLoader.LoadPersonasDirectory(Path.Combine(DataDir, "personas"));
        return scenario with { Personas = personas };
    }
}
