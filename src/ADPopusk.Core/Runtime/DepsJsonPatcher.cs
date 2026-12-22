using System.Text.Json;
using System.Text.Json.Nodes;

namespace ADPopusk.Core.Runtime;

/// <summary>
/// .NET (Core) builds the trusted platform assembly list from the application's .deps.json.
/// An assembly that is copied next to the app but not listed there is not resolved by the host,
/// so the support runtime has to be registered in the dependency manifest.
/// </summary>
internal static class DepsJsonPatcher
{
    public static bool TryPatch(
        string depsPath,
        string runtimeAssemblyName,
        string runtimeFileName,
        string assemblyFileName,
        string assemblyName,
        out string message)
    {
        message = string.Empty;
        try
        {
            string json = File.ReadAllText(depsPath);
            JsonNode? root = JsonNode.Parse(
                json,
                nodeOptions: null,
                documentOptions: new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });

            if (root is not JsonObject rootObject)
            {
                message = "Корневой элемент deps.json не является объектом.";
                return false;
            }

            if (rootObject["targets"] is not JsonObject targets || targets.Count == 0)
            {
                message = "В deps.json нет секции targets.";
                return false;
            }

            string? runtimeTargetName = rootObject["runtimeTarget"]?["name"]?.GetValue<string>();
            JsonObject target;
            if (!string.IsNullOrEmpty(runtimeTargetName) && targets[runtimeTargetName] is JsonObject namedTarget)
            {
                target = namedTarget;
            }
            else if (targets.FirstOrDefault().Value is JsonObject firstTarget)
            {
                target = firstTarget;
            }
            else
            {
                message = "Не удалось выбрать target в deps.json.";
                return false;
            }

            string runtimeKey = $"{runtimeAssemblyName}/1.0.0";
            JsonObject runtimeNode = target[runtimeKey] as JsonObject ?? new JsonObject();
            JsonObject runtimeFiles = runtimeNode["runtime"] as JsonObject ?? new JsonObject();
            runtimeFiles[runtimeFileName] = new JsonObject();
            runtimeNode["runtime"] = runtimeFiles;
            target[runtimeKey] = runtimeNode;

            JsonObject? ownerNode = null;
            foreach (var pair in target)
            {
                if (pair.Value is JsonObject node &&
                    node["runtime"] is JsonObject files &&
                    files.ContainsKey(assemblyFileName))
                {
                    ownerNode = node;
                    break;
                }
            }

            if (ownerNode == null)
            {
                string prefix = assemblyName + "/";
                foreach (var pair in target)
                {
                    if (pair.Key.StartsWith(prefix, StringComparison.Ordinal) && pair.Value is JsonObject node)
                    {
                        ownerNode = node;
                        break;
                    }
                }
            }

            if (ownerNode != null)
            {
                JsonObject dependencies = ownerNode["dependencies"] as JsonObject ?? new JsonObject();
                dependencies[runtimeKey] = new JsonObject();
                ownerNode["dependencies"] = dependencies;
            }

            JsonObject libraries = rootObject["libraries"] as JsonObject ?? new JsonObject();
            libraries[runtimeKey] = new JsonObject
            {
                ["type"] = "project",
                ["serviceable"] = false,
                ["sha512"] = string.Empty
            };
            rootObject["libraries"] = libraries;

            string output = rootObject.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(depsPath, output + Environment.NewLine);
            message = ownerNode != null
                ? "deps.json обновлён."
                : "deps.json обновлён (узел приложения не найден, добавлена только библиотека runtime).";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Не удалось обновить deps.json: {ex.Message}";
            return false;
        }
    }
}
