using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record MeshReport(
    string Format,
    string FileName,
    long FileSizeBytes,
    int VertexCount,
    int TriangleCount,
    double MinX,
    double MinY,
    double MinZ,
    double MaxX,
    double MaxY,
    double MaxZ,
    double? VolumeCm3 = null,
    string ExtraInfo = "")
{
    public bool HasBounds => MaxX >= MinX && MaxY >= MinY && MaxZ >= MinZ;
    public double SizeX => HasBounds ? MaxX - MinX : 0;
    public double SizeY => HasBounds ? MaxY - MinY : 0;
    public double SizeZ => HasBounds ? MaxZ - MinZ : 0;

    public string Summary()
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Format}: {FileName} ({FileSizeBytes / 1024.0:F1} KB)");
        if (VertexCount > 0 || TriangleCount > 0)
            sb.Append($" | Verts: {VertexCount}, Tris: {TriangleCount}");
        if (HasBounds)
            sb.Append(CultureInfo.InvariantCulture, $" | Bounds: {SizeX:0.##} x {SizeY:0.##} x {SizeZ:0.##}");
        if (VolumeCm3 is { } vol)
            sb.Append(CultureInfo.InvariantCulture, $" | Vol: {vol:0.##} cm^3");
        if (!string.IsNullOrWhiteSpace(ExtraInfo))
            sb.Append($" | {ExtraInfo}");
        return sb.ToString();
    }
}

/// <summary>
/// Pure zero-dependency 3D mesh &amp; CAD file inspector for Binary/ASCII STL, Wavefront OBJ,
/// GLB/glTF 2.0, and ISO-10303-21 STEP (.step/.stp).
/// </summary>
public static class MeshInspector
{
    public static MeshReport Inspect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path is required.", nameof(filePath));
        var full = Path.GetFullPath(filePath);
        if (!File.Exists(full))
            throw new FileNotFoundException($"3D file not found: {full}", full);

        var ext = Path.GetExtension(full).ToLowerInvariant();
        return ext switch
        {
            ".stl" => InspectStl(full),
            ".obj" => InspectObj(full),
            ".glb" => InspectGlb(full),
            ".gltf" => InspectGltfJson(full, File.ReadAllText(full), "glTF"),
            ".step" or ".stp" => InspectStep(full),
            _ => throw new NotSupportedException($"Unsupported 3D format '{ext}'. Supported: .stl, .obj, .glb, .gltf, .step, .stp."),
        };
    }

    private static MeshReport InspectStl(string path)
    {
        var fi = new FileInfo(path);
        bool isBinary = false;
        uint triCount = 0;
        if (fi.Length >= 84)
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            fs.Seek(80, SeekOrigin.Begin);
            triCount = br.ReadUInt32();
            if (84L + (long)triCount * 50L == fi.Length)
                isBinary = true;
        }
        return isBinary ? InspectBinaryStl(path, fi.Length, triCount) : InspectAsciiStl(path, fi.Length);
    }

    private static MeshReport InspectBinaryStl(string path, long size, uint triCount)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        double signedVol = 0;

        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        fs.Seek(84, SeekOrigin.Begin);
        for (uint i = 0; i < triCount; i++)
        {
            // Skip facet normal (12 bytes).
            br.ReadSingle(); br.ReadSingle(); br.ReadSingle();
            double x1 = br.ReadSingle(), y1 = br.ReadSingle(), z1 = br.ReadSingle();
            double x2 = br.ReadSingle(), y2 = br.ReadSingle(), z2 = br.ReadSingle();
            double x3 = br.ReadSingle(), y3 = br.ReadSingle(), z3 = br.ReadSingle();
            br.ReadUInt16(); // attribute byte count

            UpdateBounds(x1, y1, z1, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
            UpdateBounds(x2, y2, z2, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
            UpdateBounds(x3, y3, z3, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);

            // Signed tetrahedron volume (assuming mm units -> /1000 gives cm^3).
            signedVol += (x1 * (y2 * z3 - z2 * y3) - y1 * (x2 * z3 - z2 * x3) + z1 * (x2 * y3 - y2 * x3)) / 6.0;
        }

        if (triCount == 0) { minX = minY = minZ = maxX = maxY = maxZ = 0; }
        return new MeshReport(
            "STL (Binary)", Path.GetFileName(path), size,
            (int)Math.Min(int.MaxValue, triCount * 3L),
            (int)Math.Min(int.MaxValue, triCount),
            minX, minY, minZ, maxX, maxY, maxZ,
            VolumeCm3: Math.Abs(signedVol) / 1000.0);
    }

    private static MeshReport InspectAsciiStl(string path, long size)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        int tris = 0, verts = 0;

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("facet normal", StringComparison.OrdinalIgnoreCase)) tris++;
            else if (line.StartsWith("vertex ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                    && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                {
                    verts++;
                    UpdateBounds(x, y, z, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
                }
            }
        }
        if (verts == 0) { minX = minY = minZ = maxX = maxY = maxZ = 0; }
        return new MeshReport("STL (ASCII)", Path.GetFileName(path), size, verts, tris, minX, minY, minZ, maxX, maxY, maxZ);
    }

    private static MeshReport InspectObj(string path)
    {
        var fi = new FileInfo(path);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        int verts = 0, tris = 0, uvs = 0, normals = 0, groups = 0;
        string mtl = "";

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                    && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                {
                    verts++;
                    UpdateBounds(x, y, z, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
                }
            }
            else if (line.StartsWith("vt ", StringComparison.Ordinal)) uvs++;
            else if (line.StartsWith("vn ", StringComparison.Ordinal)) normals++;
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4) tris += parts.Length - 3;
            }
            else if (line.StartsWith("o ", StringComparison.Ordinal) || line.StartsWith("g ", StringComparison.Ordinal)) groups++;
            else if (line.StartsWith("mtllib ", StringComparison.OrdinalIgnoreCase) && mtl.Length == 0)
                mtl = line[7..].Trim();
        }
        if (verts == 0) { minX = minY = minZ = maxX = maxY = maxZ = 0; }
        var extra = $"Groups: {groups}, UVs: {uvs}, Normals: {normals}{(mtl.Length > 0 ? $", mtllib: {mtl}" : "")}";
        return new MeshReport("OBJ", fi.Name, fi.Length, verts, tris, minX, minY, minZ, maxX, maxY, maxZ, ExtraInfo: extra);
    }

    private static MeshReport InspectGlb(string path)
    {
        var fi = new FileInfo(path);
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        if (fi.Length < 20) throw new InvalidDataException("GLB file is truncated.");

        uint magic = br.ReadUInt32();
        if (magic != 0x46546C67u) throw new InvalidDataException("Invalid GLB magic header (expected 'glTF').");
        uint version = br.ReadUInt32();
        br.ReadUInt32(); // total length
        uint chunkLen = br.ReadUInt32();
        uint chunkType = br.ReadUInt32();
        if (chunkType != 0x4E4F534Au) throw new InvalidDataException("First GLB chunk is not JSON.");
        if (chunkLen > fi.Length - 20) throw new InvalidDataException("GLB JSON chunk exceeds file size.");

        var jsonBytes = br.ReadBytes((int)chunkLen);
        var json = Encoding.UTF8.GetString(jsonBytes);
        return InspectGltfJson(path, json, $"GLB v{version}");
    }

    private static MeshReport InspectGltfJson(string path, string json, string formatLabel)
    {
        var fi = new FileInfo(path);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        int CountArr(string prop) => root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Array ? el.GetArrayLength() : 0;
        int scenes = CountArr("scenes"), nodes = CountArr("nodes"), meshes = CountArr("meshes");
        int materials = CountArr("materials"), textures = CountArr("textures"), anims = CountArr("animations");

        string generator = "";
        if (root.TryGetProperty("asset", out var asset) && asset.ValueKind == JsonValueKind.Object
            && asset.TryGetProperty("generator", out var genEl) && genEl.ValueKind == JsonValueKind.String)
            generator = genEl.GetString() ?? "";

        var meshNames = new List<string>();
        if (root.TryGetProperty("meshes", out var mArr) && mArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in mArr.EnumerateArray())
            {
                if (meshNames.Count >= 6) break;
                if (m.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nEl.GetString()))
                    meshNames.Add(nEl.GetString()!);
            }
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        int verts = 0;
        if (root.TryGetProperty("accessors", out var accArr) && accArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var acc in accArr.EnumerateArray())
            {
                var type = acc.TryGetProperty("type", out var tEl) ? tEl.GetString() : "";
                if (type != "VEC3") continue;
                if (acc.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Array && mn.GetArrayLength() == 3
                    && acc.TryGetProperty("max", out var mx) && mx.ValueKind == JsonValueKind.Array && mx.GetArrayLength() == 3)
                {
                    if (acc.TryGetProperty("count", out var cEl) && cEl.ValueKind == JsonValueKind.Number)
                        verts += cEl.GetInt32();
                    UpdateBounds(mn[0].GetDouble(), mn[1].GetDouble(), mn[2].GetDouble(), ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
                    UpdateBounds(mx[0].GetDouble(), mx[1].GetDouble(), mx[2].GetDouble(), ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
                }
            }
        }
        bool hasBbox = !double.IsInfinity(minX);
        if (!hasBbox) { minX = minY = minZ = maxX = maxY = maxZ = 0; }

        var extraParts = new List<string> { $"Scenes:{scenes} Nodes:{nodes} Meshes:{meshes} Mats:{materials} Tex:{textures} Anims:{anims}" };
        if (meshNames.Count > 0) extraParts.Add($"Names:[{string.Join(", ", meshNames)}]");
        if (generator.Length > 0) extraParts.Add($"Gen:{generator}");
        return new MeshReport(formatLabel, fi.Name, fi.Length, verts, 0, minX, minY, minZ, maxX, maxY, maxZ, ExtraInfo: string.Join(" | ", extraParts));
    }

    private static MeshReport InspectStep(string path)
    {
        var fi = new FileInfo(path);
        var text = File.ReadAllText(path);
        var schemaMatch = Regex.Match(text, @"FILE_SCHEMA\s*\(\s*\(\s*'([^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var nameMatch = Regex.Match(text, @"FILE_NAME\s*\(\s*'([^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        int solids = Regex.Matches(text, @"\bMANIFOLD_SOLID_BREP\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;
        int faces = Regex.Matches(text, @"\bADVANCED_FACE\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;
        int products = Regex.Matches(text, @"\bPRODUCT\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;

        var schema = schemaMatch.Success ? schemaMatch.Groups[1].Value : "unknown";
        var docName = nameMatch.Success ? nameMatch.Groups[1].Value : fi.Name;
        var extra = $"Schema: {schema} | Name: {docName} | Solids: {solids}, Faces: {faces}, Products: {products}";
        return new MeshReport("STEP", fi.Name, fi.Length, 0, 0, 0, 0, 0, 0, 0, 0, ExtraInfo: extra);
    }

    private static void UpdateBounds(double x, double y, double z,
        ref double minX, ref double minY, ref double minZ,
        ref double maxX, ref double maxY, ref double maxZ)
    {
        if (x < minX) minX = x; if (x > maxX) maxX = x;
        if (y < minY) minY = y; if (y > maxY) maxY = y;
        if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
    }
}

public sealed record UnityProjectInfo(
    string ProjectDir,
    string EditorVersion,
    string RenderPipeline,
    int SceneCount,
    int ScriptCount,
    IReadOnlyList<string> KeyPackages);

/// <summary>
/// Pure Unity project inspector, safe UPM manifest.json editor, and C# script generator.
/// </summary>
public static class UnityProjectInspector
{
    private static readonly (string Id, string Label)[] NotablePackages =
    {
        ("com.unity.inputsystem", "InputSystem"),
        ("com.unity.cinemachine", "Cinemachine"),
        ("com.unity.ai.navigation", "AINavigation"),
        ("com.unity.localization", "Localization"),
        ("com.unity.netcode.gameobjects", "Netcode"),
        ("com.unity.timeline", "Timeline"),
        ("com.unity.shadergraph", "ShaderGraph"),
        ("com.unity.xr.openxr", "OpenXR"),
    };

    public static UnityProjectInfo Inspect(string projectDir)
    {
        var root = Path.GetFullPath(projectDir);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Unity project directory not found: {root}");

        string version = "unknown";
        var verFile = Path.Combine(root, "ProjectSettings", "ProjectVersion.txt");
        if (File.Exists(verFile))
        {
            foreach (var line in File.ReadLines(verFile))
            {
                if (line.StartsWith("m_EditorVersion:", StringComparison.OrdinalIgnoreCase))
                {
                    version = line["m_EditorVersion:".Length..].Trim();
                    break;
                }
            }
        }

        string pipeline = "Built-in";
        var keyPkgs = new List<string>();
        var manifestPath = Path.Combine(root, "Packages", "manifest.json");
        if (File.Exists(manifestPath))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (doc.RootElement.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
            {
                if (deps.TryGetProperty("com.unity.render-pipelines.universal", out _)) pipeline = "URP";
                else if (deps.TryGetProperty("com.unity.render-pipelines.high-definition", out _)) pipeline = "HDRP";
                foreach (var (id, label) in NotablePackages)
                    if (deps.TryGetProperty(id, out var vEl)) keyPkgs.Add($"{label} ({vEl.GetString()})");
            }
        }

        int scenes = 0, scripts = 0;
        var assetsDir = Path.Combine(root, "Assets");
        if (Directory.Exists(assetsDir))
        {
            try
            {
                scenes = Directory.EnumerateFiles(assetsDir, "*.unity", SearchOption.AllDirectories).Count();
                scripts = Directory.EnumerateFiles(assetsDir, "*.cs", SearchOption.AllDirectories).Count();
            }
            catch { }
        }
        return new UnityProjectInfo(root, version, pipeline, scenes, scripts, keyPkgs);
    }

    public static string UpsertPackage(string projectDir, string packageId, string version)
    {
        var manifestPath = Path.Combine(Path.GetFullPath(projectDir), "Packages", "manifest.json");
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"Unity manifest.json not found: {manifestPath}", manifestPath);

        var rootNode = JsonNode.Parse(File.ReadAllText(manifestPath))?.AsObject()
            ?? throw new InvalidDataException("Could not parse manifest.json as JSON object.");
        var deps = rootNode["dependencies"]?.AsObject();
        if (deps is null)
        {
            deps = new JsonObject();
            rootNode["dependencies"] = deps;
        }
        deps[packageId.Trim()] = version.Trim();

        var formatted = rootNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(manifestPath, formatted, new UTF8Encoding(false));
        return manifestPath;
    }

    public static string GenerateScript(string className, string template)
    {
        var safeName = Regex.Replace(className?.Trim() ?? "NewScript", @"[^A-Za-z0-9_]", "");
        if (safeName.Length == 0 || char.IsDigit(safeName[0])) safeName = "Script_" + safeName;

        return (template ?? "monobehaviour").Trim().ToLowerInvariant().Replace('-', '_') switch
        {
            "scriptable_object" or "so" => $$"""
                using UnityEngine;

                [CreateAssetMenu(fileName = "{{safeName}}", menuName = "JARVIS/{{safeName}}")]
                public class {{safeName}} : ScriptableObject
                {
                    public string displayName = "{{safeName}}";
                }
                """,
            "editor_window" or "editor" => $$"""
                #if UNITY_EDITOR
                using UnityEditor;
                using UnityEngine;

                public class {{safeName}} : EditorWindow
                {
                    [MenuItem("Tools/JARVIS/{{safeName}}")]
                    public static void ShowWindow() => GetWindow<{{safeName}}>("{{safeName}}");

                    private void OnGUI()
                    {
                        GUILayout.Label("{{safeName}}", EditorStyles.boldLabel);
                        if (GUILayout.Button("Run")) Debug.Log("{{safeName}} executed.");
                    }
                }
                #endif
                """,
            "ci_build" or "build" => $$"""
                #if UNITY_EDITOR
                using System;
                using UnityEditor;
                using UnityEngine;

                public static class {{safeName}}
                {
                    public static void PerformBuild()
                    {
                        try
                        {
                            var options = new BuildPlayerOptions
                            {
                                scenes = new[] { "Assets/Scenes/SampleScene.unity" },
                                locationPathName = "Builds/Win64/Game.exe",
                                target = BuildTarget.StandaloneWindows64,
                                options = BuildOptions.None
                            };
                            var report = BuildPipeline.BuildPlayer(options);
                            bool ok = report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded;
                            Debug.Log($"Build result: {report.summary.result} ({report.summary.totalErrors} errors)");
                            EditorApplication.Exit(ok ? 0 : 1);
                        }
                        catch (Exception ex)
                        {
                            Debug.LogError(ex);
                            EditorApplication.Exit(1);
                        }
                    }
                }
                #endif
                """,
            _ => $$"""
                using UnityEngine;

                public class {{safeName}} : MonoBehaviour
                {
                    private void Start()
                    {
                    }

                    private void Update()
                    {
                    }
                }
                """,
        };
    }
}

public sealed record UnrealProjectInfo(
    string UProjectPath,
    string EngineAssociation,
    IReadOnlyList<string> Modules,
    bool HasPythonPlugin,
    bool HasEditorScriptingUtilities,
    bool HasInitUnrealPy,
    string DefaultMap,
    bool? NaniteEnabled,
    bool? LumenEnabled);

/// <summary>
/// Pure Unreal Engine 5 .uproject &amp; DefaultEngine.ini inspector.
/// </summary>
public static class UnrealProjectInspector
{
    public static UnrealProjectInfo Inspect(string pathOrUproject)
    {
        var full = Path.GetFullPath(pathOrUproject);
        string uproject = full;
        if (Directory.Exists(full))
            uproject = Directory.EnumerateFiles(full, "*.uproject", SearchOption.TopDirectoryOnly).FirstOrDefault()
                ?? throw new FileNotFoundException($"No .uproject file found in {full}");
        if (!File.Exists(uproject))
            throw new FileNotFoundException($".uproject file not found: {uproject}", uproject);

        var projectDir = Path.GetDirectoryName(uproject) ?? "";
        using var doc = JsonDocument.Parse(File.ReadAllText(uproject));
        var root = doc.RootElement;

        var engine = root.TryGetProperty("EngineAssociation", out var eEl) ? (eEl.GetString() ?? "unknown") : "unknown";
        var modules = new List<string>();
        if (root.TryGetProperty("Modules", out var mArr) && mArr.ValueKind == JsonValueKind.Array)
            foreach (var m in mArr.EnumerateArray())
                if (m.TryGetProperty("Name", out var nEl) && nEl.GetString() is { } n) modules.Add(n);

        bool hasPy = false, hasUtil = false;
        if (root.TryGetProperty("Plugins", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in pArr.EnumerateArray())
            {
                var name = p.TryGetProperty("Name", out var nEl) ? nEl.GetString() ?? "" : "";
                bool enabled = !p.TryGetProperty("Enabled", out var enEl) || enEl.ValueKind == JsonValueKind.True;
                if (!enabled) continue;
                if (name.Equals("PythonScriptPlugin", StringComparison.OrdinalIgnoreCase)) hasPy = true;
                if (name.Equals("EditorScriptingUtilities", StringComparison.OrdinalIgnoreCase)) hasUtil = true;
            }
        }

        string defaultMap = "";
        bool? nanite = null, lumen = null;
        var iniPath = Path.Combine(projectDir, "Config", "DefaultEngine.ini");
        if (File.Exists(iniPath))
        {
            foreach (var raw in File.ReadLines(iniPath))
            {
                var line = raw.Trim();
                if (line.StartsWith("GameDefaultMap=", StringComparison.OrdinalIgnoreCase))
                    defaultMap = line["GameDefaultMap=".Length..].Trim();
                else if (line.StartsWith("r.Nanite=", StringComparison.OrdinalIgnoreCase) || line.StartsWith("r.Nanite.ProjectEnabled=", StringComparison.OrdinalIgnoreCase))
                    nanite = line.EndsWith("1") || line.EndsWith("true", StringComparison.OrdinalIgnoreCase);
                else if (line.StartsWith("r.DynamicGlobalIlluminationMethod=", StringComparison.OrdinalIgnoreCase))
                    lumen = line.EndsWith("1");
            }
        }

        bool hasInit = File.Exists(Path.Combine(projectDir, "Content", "Python", "init_unreal.py"));
        return new UnrealProjectInfo(uproject, engine, modules, hasPy, hasUtil, hasInit, defaultMap, nanite, lumen);
    }
}

/// <summary>
/// Curated Blender 4.x/5.x bpy recipes and parametric OpenSCAD templates.
/// </summary>
public static class ThreeDSnippetLib
{
    private static readonly Dictionary<string, (string Description, string Code)> BlenderRecipes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["studio_lighting"] = (
            "Three-point studio lighting rig (Key, Fill, Rim Area lights) aimed at origin.",
            "import bpy, math\nfor name, loc, energy, size in [('Key', (4,-4,4), 250, 2.5), ('Fill', (-4,-2,2.5), 90, 3.0), ('Rim', (0,4.5,3.5), 180, 2.0)]:\n    ld = bpy.data.lights.new(name, 'AREA'); ld.energy = energy; ld.size = size\n    lo = bpy.data.objects.new(name, ld); lo.location = loc; bpy.context.collection.objects.link(lo)\n    c = lo.constraints.new('TRACK_TO'); c.target = bpy.context.active_object; c.track_axis = 'TRACK_NEGATIVE_Z'; c.up_axis = 'UP_Y'"),
        ["turntable"] = (
            "360-degree turntable camera animation around active object over 120 frames.",
            "import bpy, math\ns = bpy.context.scene; s.frame_start, s.frame_end = 1, 120\nempty = bpy.data.objects.new('TurntablePivot', None); bpy.context.collection.objects.link(empty)\ncam = s.camera; cam.parent = empty\nempty.rotation_euler = (0,0,0); empty.keyframe_insert('rotation_euler', frame=1)\nempty.rotation_euler = (0,0,math.tau); empty.keyframe_insert('rotation_euler', frame=121)"),
        ["clean_mesh"] = (
            "Apply scale, merge duplicate vertices, and recalculate outward normals on active mesh.",
            "import bpy\nobj = bpy.context.active_object\nbpy.ops.object.transform_apply(location=False, rotation=False, scale=True)\nbpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT')\nbpy.ops.mesh.remove_doubles(threshold=0.0001); bpy.ops.mesh.normals_make_consistent(inside=False)\nbpy.ops.object.mode_set(mode='OBJECT')"),
        ["export_glb"] = (
            "Export scene to Draco-ready GLB with modifiers applied.",
            "import bpy\nbpy.ops.export_scene.gltf(filepath='output.glb', export_format='GLB', export_apply=True, export_materials='EXPORT')"),
        ["export_fbx_unity"] = (
            "Export FBX cleanly scaled and oriented for Unity (-Z Forward, Y Up).",
            "import bpy\nbpy.ops.export_scene.fbx(filepath='output_unity.fbx', apply_scale_options='FBX_SCALE_ALL', axis_forward='-Z', axis_up='Y', bake_space_transform=True)"),
        ["export_fbx_unreal"] = (
            "Export FBX cleanly scaled for Unreal Engine (X Forward, Z Up, Face smoothing).",
            "import bpy\nbpy.ops.export_scene.fbx(filepath='output_unreal.fbx', apply_scale_options='FBX_SCALE_ALL', axis_forward='X', axis_up='Z', mesh_smooth_type='FACE')"),
        ["export_stl"] = (
            "Export binary STL for 3D printing (Blender 4.1+ wm.stl_export with legacy fallback).",
            "import bpy\nif hasattr(bpy.ops.wm, 'stl_export'):\n    bpy.ops.wm.stl_export(filepath='output.stl', apply_modifiers=True, ascii_format=False)\nelse:\n    bpy.ops.export_mesh.stl(filepath='output.stl', use_selection=False, apply_modifiers=True, ascii=False)"),
        ["pbr_material"] = (
            "Assign a clean Principled BSDF material with metallic/roughness controls.",
            "import bpy\nmat = bpy.data.materials.new('JARVIS_PBR'); mat.use_nodes = True\nbsdf = mat.node_tree.nodes.get('Principled BSDF')\nbsdf.inputs['Base Color'].default_value = (0.12, 0.45, 0.65, 1.0)\nbsdf.inputs['Metallic'].default_value = 0.2; bsdf.inputs['Roughness'].default_value = 0.35\nbpy.context.active_object.data.materials.append(mat)"),
        ["bevel_subsurf"] = (
            "Add non-destructive Bevel + Subdivision Surface modifier stack.",
            "import bpy\nobj = bpy.context.active_object\nbev = obj.modifiers.new('Bevel', 'BEVEL'); bev.width = 0.02; bev.segments = 3\nsub = obj.modifiers.new('Subsurf', 'SUBSURF'); sub.levels = 2; sub.render_levels = 3"),
    };

    public static IReadOnlyList<string> BlenderRecipeNames => BlenderRecipes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    public static (string Description, string Code)? GetBlenderRecipe(string? name) =>
        !string.IsNullOrWhiteSpace(name) && BlenderRecipes.TryGetValue(name.Trim().Replace('-', '_'), out var entry)
            ? entry
            : null;

    public static string DescribeBlenderRecipes() =>
        string.Join("\n", BlenderRecipes.OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(kv => $"- {kv.Key}: {kv.Value.Description}"));

    public static readonly IReadOnlyList<string> OpenScadTemplates = new[] { "enclosure", "bracket", "standoff" };

    public static string GetOpenScadTemplate(string template, double w = 80, double d = 50, double h = 28, double wall = 2.5, double hole = 3.2) =>
        (template ?? "enclosure").Trim().ToLowerInvariant() switch
        {
            "bracket" => string.Create(CultureInfo.InvariantCulture, $$"""
                // Parametric L-Bracket generated by JARVIS
                width = {{w:0.##}};
                height = {{h:0.##}};
                depth = {{d:0.##}};
                thick = {{wall:0.##}};
                hole_d = {{hole:0.##}};
                $fn = 48;

                difference() {
                    union() {
                        cube([width, depth, thick]);
                        cube([thick, depth, height]);
                    }
                    translate([width * 0.65, depth * 0.5, -1]) cylinder(h = thick + 2, d = hole_d);
                    translate([-1, depth * 0.5, height * 0.65]) rotate([0, 90, 0]) cylinder(h = thick + 2, d = hole_d);
                }
                """),
            "standoff" => string.Create(CultureInfo.InvariantCulture, $$"""
                // Parametric PCB Standoff generated by JARVIS
                outer_d = {{Math.Max(6, hole * 2.5):0.##}};
                inner_d = {{hole:0.##}};
                height = {{h:0.##}};
                $fn = 48;

                difference() {
                    cylinder(h = height, d = outer_d);
                    translate([0, 0, -0.5]) cylinder(h = height + 1, d = inner_d);
                }
                """),
            _ => string.Create(CultureInfo.InvariantCulture, $$"""
                // Parametric Electronics Enclosure generated by JARVIS
                w = {{w:0.##}};
                d = {{d:0.##}};
                h = {{h:0.##}};
                wall = {{wall:0.##}};
                hole_d = {{hole:0.##}};
                $fn = 48;

                difference() {
                    minkowski() {
                        cube([w - 4, d - 4, h]);
                        cylinder(r = 2, h = 0.01);
                    }
                    translate([wall, wall, wall])
                        cube([w - 4 - wall * 2, d - 4 - wall * 2, h + 1]);
                    // Side cable cutout
                    translate([-3, d * 0.35, wall + 4])
                        cube([wall + 6, 12, 8]);
                }
                // Corner mounting bosses
                for (px = [wall + 3, w - 4 - wall - 3], py = [wall + 3, d - 4 - wall - 3]) {
                    translate([px, py, wall]) difference() {
                        cylinder(h = h * 0.6, d = hole_d + 4);
                        cylinder(h = h * 0.6 + 1, d = hole_d);
                    }
                }
                """),
        };
}
