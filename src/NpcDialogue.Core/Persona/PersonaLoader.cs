using System.Text.Json;
using System.Text.Json.Serialization;
using NpcDialogue.Core.Model;

namespace NpcDialogue.Core.Persona;

/// <summary>
/// 性格卡 / 剧本 JSON 加载。统一 camelCase、大小写不敏感、枚举按字符串读写，
/// 方便策划直接手写 JSON（也可在 Unity 侧换成 Newtonsoft 或 ScriptableObject 导出）。
/// </summary>
public static class PersonaLoader
{
    public static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    public static JsonSerializerOptions CreateOptions()
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        opts.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return opts;
    }

    public static PersonaCard LoadPersona(string path)
    {
        var json = File.ReadAllText(path);
        return LoadPersonaFromText(json);
    }

    /// <summary>从 JSON 文本加载性格卡（Unity TextAsset / 远程配置 / ScriptableObject 导出可用）。</summary>
    public static PersonaCard LoadPersonaFromText(string json) =>
        JsonSerializer.Deserialize<PersonaCard>(json, JsonOptions)
        ?? throw new InvalidDataException("无法解析性格卡 JSON。");

    public static IReadOnlyList<PersonaCard> LoadPersonasDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"性格卡目录不存在: {directory}");
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(LoadPersona)
            .ToList();
    }

    public static Scenario LoadScenario(string path)
    {
        var json = File.ReadAllText(path);
        return LoadScenarioFromText(json);
    }

    /// <summary>从 JSON 文本加载剧本。</summary>
    public static Scenario LoadScenarioFromText(string json) =>
        JsonSerializer.Deserialize<Scenario>(json, JsonOptions)
        ?? throw new InvalidDataException("无法解析剧本 JSON。");
}
