using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 3 3D Design, Game Engine &amp; CAD Bridge:
/// 1. Pure mesh/CAD inspection (.stl, .obj, .glb, .gltf, .step/.stp).
/// 2. Headless Blender CLI conversion/rendering/recipes (4.1+ wm.stl_export compatible).
/// 3. OpenSCAD parametric template generator &amp; STL/3MF compiler.
/// 4. Unity project inspector, safe manifest.json package editor, C# scaffolder &amp; batchmode runner.
/// 5. Unreal Engine 5 .uproject/ini inspector &amp; headless Python script runner.
/// </summary>
internal static class ThreeDBridge
{
    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "presets" => Task.FromResult(RunPresets()),
            "inspect" => Task.FromResult(RunInspect(args)),
            "blender_recipes" => Task.FromResult(RunBlenderRecipes(args)),
            "blender_convert" => RunBlenderConvertAsync(args, ct),
            "blender_render" => RunBlenderRenderAsync(args, ct),
            "blender_py" => RunBlenderPyAsync(args, ct),
            "openscad" => RunOpenScadAsync(args, ct),
            "cad_template" => Task.FromResult(RunCadTemplate(args)),
            "unity_info" => Task.FromResult(RunUnityInfo(args)),
            "unity_package" => Task.FromResult(RunUnityPackage(args)),
            "unity_script" => Task.FromResult(RunUnityScript(args)),
            "unity_batch" => RunUnityBatchAsync(args, ct),
            "unreal_info" => Task.FromResult(RunUnrealInfo(args)),
            "unreal_py" => RunUnrealPyAsync(args, ct),
            _ => throw new Miss($"Unknown 3d action '{act}'. Use presets, inspect, blender_recipes, blender_convert, blender_render, blender_py, openscad, cad_template, unity_info, unity_package, unity_script, unity_batch, unreal_info, or unreal_py."),
        };
    }

    // -------------------------------------------------------------------------
    // Standard-Path Tool Finders (zero shell poking)
    // -------------------------------------------------------------------------

    private static string? FindInPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public static string? FindBlender()
    {
        if (FindInPath("blender.exe") is { } p) return p;
        try
        {
            const string root = @"C:\Program Files\Blender Foundation";
            if (Directory.Exists(root))
            {
                foreach (var dir in Directory.EnumerateDirectories(root, "Blender*")
                    .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                {
                    var exe = Path.Combine(dir, "blender.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        catch { }
        return null;
    }

    public static string? FindOpenScad()
    {
        if (FindInPath("openscad.exe") is { } p) return p;
        const string def = @"C:\Program Files\OpenSCAD\openscad.exe";
        return File.Exists(def) ? def : null;
    }

    public static string? FindUnityEditor(string? versionHint = null)
    {
        try
        {
            const string root = @"C:\Program Files\Unity\Hub\Editor";
            if (!Directory.Exists(root)) return null;
            if (!string.IsNullOrWhiteSpace(versionHint))
            {
                var exact = Path.Combine(root, versionHint.Trim(), "Editor", "Unity.exe");
                if (File.Exists(exact)) return exact;
            }
            foreach (var dir in Directory.EnumerateDirectories(root)
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                var exe = Path.Combine(dir, "Editor", "Unity.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch { }
        return null;
    }

    public static string? FindUnrealEditorCmd(string? versionHint = null)
    {
        try
        {
            const string root = @"C:\Program Files\Epic Games";
            if (!Directory.Exists(root)) return null;
            if (!string.IsNullOrWhiteSpace(versionHint))
            {
                var exact = Path.Combine(root, "UE_" + versionHint.Trim(), "Engine", "Binaries", "Win64", "UnrealEditor-Cmd.exe");
                if (File.Exists(exact)) return exact;
            }
            foreach (var dir in Directory.EnumerateDirectories(root, "UE_*")
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                var exe = Path.Combine(dir, "Engine", "Binaries", "Win64", "UnrealEditor-Cmd.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch { }
        return null;
    }

    // -------------------------------------------------------------------------
    // Safe Subprocess Runner
    // -------------------------------------------------------------------------

    private sealed record ProcResult(int ExitCode, string StdOut, string StdErr);

    private static async Task<ProcResult> RunProcessAsync(string exePath, IReadOnlyList<string> argList, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in argList) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new Miss($"Could not start {Path.GetFileName(exePath)}.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        try { await proc.WaitForExitAsync(linked.Token); }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            throw new Miss($"{Path.GetFileName(exePath)} timed out after {timeout.TotalSeconds:F0}s.");
        }
        return new ProcResult(proc.ExitCode, await outTask, await errTask);
    }

    // -------------------------------------------------------------------------
    // Actions
    // -------------------------------------------------------------------------

    private static string RunPresets() =>
        "3D Actions: presets, inspect, blender_recipes, blender_convert, blender_render, blender_py, openscad, cad_template, unity_info, unity_package, unity_script, unity_batch, unreal_info, unreal_py"
        + "\nBlender recipes: " + string.Join(", ", ThreeDSnippetLib.BlenderRecipeNames)
        + "\nOpenSCAD templates: " + string.Join(", ", ThreeDSnippetLib.OpenScadTemplates)
        + "\nUnity script templates: monobehaviour, scriptable_object, editor_window, ci_build";

    private static string RunInspect(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "inspect");
        try { return MeshInspector.Inspect(path).Summary(); }
        catch (Exception ex) { throw new Miss(ex.Message); }
    }

    private static string RunBlenderRecipes(string args)
    {
        var map = ParseMap(args);
        var name = map.TryGetValue("name", out var n) ? n : map.TryGetValue("value", out var v) ? v : "list";
        if (string.IsNullOrWhiteSpace(name) || name.Equals("list", StringComparison.OrdinalIgnoreCase))
            return "Blender bpy Recipes:\n" + ThreeDSnippetLib.DescribeBlenderRecipes();
        var rec = ThreeDSnippetLib.GetBlenderRecipe(name)
            ?? throw new Miss($"Unknown Blender recipe '{name}'. Available: {string.Join(", ", ThreeDSnippetLib.BlenderRecipeNames)}");
        return $"Blender Recipe '{name}': {rec.Description}\nCode:\n{rec.Code}";
    }

    private static async Task<string> RunBlenderConvertAsync(string args, CancellationToken ct)
    {
        var blender = FindBlender() ?? throw new Miss("Blender was not found (checked PATH and Program Files\\Blender Foundation).");
        var map = ParseMap(args);
        var input = RequireFile(map, "blender_convert");
        var toFmt = (map.TryGetValue("to", out var t) ? t : "glb").Trim().ToLowerInvariant().TrimStart('.');
        if (toFmt is not ("glb" or "fbx" or "stl" or "obj"))
            throw new Miss("blender_convert 'to' must be glb, fbx, stl, or obj.");
        var target = (map.TryGetValue("target", out var tg) ? tg : "web").Trim().ToLowerInvariant();
        var outPath = BuildOut(map, input, target is "unity" or "unreal" ? $"_{target}" : "", "." + toFmt);
        var inExt = Path.GetExtension(input).ToLowerInvariant();

        var sb = new StringBuilder();
        sb.AppendLine("import bpy, sys");
        if (inExt != ".blend")
        {
            sb.AppendLine("bpy.ops.wm.read_factory_settings(use_empty=True)");
            sb.AppendLine(inExt switch
            {
                ".glb" or ".gltf" => $"bpy.ops.import_scene.gltf(filepath={PyStr(input)})",
                ".fbx" => $"bpy.ops.import_scene.fbx(filepath={PyStr(input)})",
                ".obj" => $"bpy.ops.wm.obj_import(filepath={PyStr(input)}) if hasattr(bpy.ops.wm, 'obj_import') else bpy.ops.import_scene.obj(filepath={PyStr(input)})",
                ".stl" => $"bpy.ops.wm.stl_import(filepath={PyStr(input)}) if hasattr(bpy.ops.wm, 'stl_import') else bpy.ops.import_mesh.stl(filepath={PyStr(input)})",
                _ => throw new Miss($"Unsupported Blender input extension '{inExt}'."),
            });
        }
        sb.AppendLine("_ = bpy.context.evaluated_depsgraph_get()");
        sb.AppendLine(toFmt switch
        {
            "glb" => $"bpy.ops.export_scene.gltf(filepath={PyStr(outPath)}, export_format='GLB', export_apply=True, export_materials='EXPORT')",
            "fbx" when target == "unity" => $"bpy.ops.export_scene.fbx(filepath={PyStr(outPath)}, apply_scale_options='FBX_SCALE_ALL', axis_forward='-Z', axis_up='Y', bake_space_transform=True)",
            "fbx" when target == "unreal" => $"bpy.ops.export_scene.fbx(filepath={PyStr(outPath)}, apply_scale_options='FBX_SCALE_ALL', axis_forward='X', axis_up='Z', mesh_smooth_type='FACE')",
            "fbx" => $"bpy.ops.export_scene.fbx(filepath={PyStr(outPath)}, apply_scale_options='FBX_SCALE_ALL')",
            "stl" => $"bpy.ops.wm.stl_export(filepath={PyStr(outPath)}, apply_modifiers=True, ascii_format=False) if hasattr(bpy.ops.wm, 'stl_export') else bpy.ops.export_mesh.stl(filepath={PyStr(outPath)}, use_selection=False, apply_modifiers=True, ascii=False)",
            "obj" => $"bpy.ops.wm.obj_export(filepath={PyStr(outPath)}) if hasattr(bpy.ops.wm, 'obj_export') else bpy.ops.export_scene.obj(filepath={PyStr(outPath)})",
            _ => "",
        });

        var tempPy = Path.Combine(Path.GetTempPath(), $"jarvis_bl_conv_{Guid.NewGuid():N}.py");
        try
        {
            await File.WriteAllTextAsync(tempPy, sb.ToString(), new UTF8Encoding(false), ct);
            var cmd = inExt == ".blend"
                ? new[] { "-b", input, "--python", tempPy }
                : new[] { "-b", "--python", tempPy };
            var res = await RunProcessAsync(blender, cmd, TimeSpan.FromMinutes(3), ct);
            if (res.ExitCode != 0 || !File.Exists(outPath))
                throw new Miss($"Blender conversion failed: {Tail(res.StdErr + "\n" + res.StdOut)}");
            return $"Converted {Path.GetFileName(input)} -> {outPath} (target={target})";
        }
        finally
        {
            try { if (File.Exists(tempPy)) File.Delete(tempPy); } catch { }
        }
    }

    private static async Task<string> RunBlenderRenderAsync(string args, CancellationToken ct)
    {
        var blender = FindBlender() ?? throw new Miss("Blender was not found (checked PATH and Program Files\\Blender Foundation).");
        var map = ParseMap(args);
        var input = RequireFile(map, "blender_render");
        int frame = Math.Max(1, (int)Math.Round(GetDouble(map, "frame", 1)));
        int w = Math.Clamp((int)Math.Round(GetDouble(map, "width", 1920)), 160, 7680);
        int h = Math.Clamp((int)Math.Round(GetDouble(map, "height", 1080)), 160, 4320);
        int samples = Math.Clamp((int)Math.Round(GetDouble(map, "samples", 64)), 4, 2048);
        var engine = (map.TryGetValue("engine", out var e) ? e : "eevee").Trim().ToLowerInvariant();
        var engineId = engine == "cycles" ? "CYCLES" : "BLENDER_EEVEE_NEXT";
        var outPath = BuildOut(map, input, $"_f{frame}", ".png");

        var py = $$"""
            import bpy
            s = bpy.context.scene
            s.render.image_settings.file_format = 'PNG'
            s.render.resolution_x = {{w}}
            s.render.resolution_y = {{h}}
            s.render.filepath = {{PyStr(outPath)}}
            s.frame_set({{frame}})
            try:
                s.render.engine = '{{engineId}}'
            except Exception:
                s.render.engine = 'BLENDER_EEVEE'
            if s.render.engine == 'CYCLES':
                s.cycles.samples = {{samples}}
            bpy.ops.render.render(write_still=True)
            """;
        var tempPy = Path.Combine(Path.GetTempPath(), $"jarvis_bl_ren_{Guid.NewGuid():N}.py");
        try
        {
            await File.WriteAllTextAsync(tempPy, py, new UTF8Encoding(false), ct);
            var res = await RunProcessAsync(blender, new[] { "-b", input, "--python", tempPy }, TimeSpan.FromMinutes(10), ct);
            if (res.ExitCode != 0 || !File.Exists(outPath))
                throw new Miss($"Blender render failed: {Tail(res.StdErr + "\n" + res.StdOut)}");
            return $"Rendered {w}x{h} frame {frame} ({engine}) -> {outPath}";
        }
        finally
        {
            try { if (File.Exists(tempPy)) File.Delete(tempPy); } catch { }
        }
    }

    private static async Task<string> RunBlenderPyAsync(string args, CancellationToken ct)
    {
        var blender = FindBlender() ?? throw new Miss("Blender was not found.");
        var map = ParseMap(args);
        var input = RequireFile(map, "blender_py");
        var outPath = BuildOut(map, input, "_out", ".blend");

        string scriptPath;
        bool isTemp = false;
        if (map.TryGetValue("recipe", out var recipeName) && !string.IsNullOrWhiteSpace(recipeName))
        {
            var rec = ThreeDSnippetLib.GetBlenderRecipe(recipeName)
                ?? throw new Miss($"Unknown Blender recipe '{recipeName}'.");
            scriptPath = Path.Combine(Path.GetTempPath(), $"jarvis_bl_rec_{Guid.NewGuid():N}.py");
            var body = rec.Code + $"\nimport bpy\nbpy.ops.wm.save_as_mainfile(filepath={PyStr(outPath)})\n";
            await File.WriteAllTextAsync(scriptPath, body, new UTF8Encoding(false), ct);
            isTemp = true;
        }
        else if (map.TryGetValue("script", out var sPath) && !string.IsNullOrWhiteSpace(sPath))
        {
            scriptPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(sPath));
            if (!File.Exists(scriptPath)) throw new Miss($"Python script not found: {scriptPath}");
        }
        else
        {
            throw new Miss("blender_py requires recipe=<name> or script=<file.py>.");
        }

        try
        {
            var res = await RunProcessAsync(blender, new[] { "-b", input, "--python", scriptPath }, TimeSpan.FromMinutes(5), ct);
            if (res.ExitCode != 0) throw new Miss($"Blender script failed: {Tail(res.StdErr + "\n" + res.StdOut)}");
            return isTemp
                ? $"Applied Blender recipe to {Path.GetFileName(input)} -> {outPath}"
                : $"Executed {Path.GetFileName(scriptPath)} on {Path.GetFileName(input)}.";
        }
        finally
        {
            if (isTemp) { try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { } }
        }
    }

    private static async Task<string> RunOpenScadAsync(string args, CancellationToken ct)
    {
        var scadExe = FindOpenScad() ?? throw new Miss("OpenSCAD was not found (checked PATH and C:\\Program Files\\OpenSCAD).");
        var map = ParseMap(args);
        string scadPath;
        bool isTemp = false;

        if (map.TryGetValue("path", out var p) && !string.IsNullOrWhiteSpace(p))
        {
            scadPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
            if (!File.Exists(scadPath)) throw new Miss($"OpenSCAD file not found: {scadPath}");
        }
        else if (map.TryGetValue("template", out var tpl) && !string.IsNullOrWhiteSpace(tpl))
        {
            scadPath = Path.Combine(Path.GetTempPath(), $"jarvis_scad_{Guid.NewGuid():N}.scad");
            var code = ThreeDSnippetLib.GetOpenScadTemplate(tpl,
                GetDouble(map, "w", 80), GetDouble(map, "d", 50), GetDouble(map, "h", 28),
                GetDouble(map, "wall", 2.5), GetDouble(map, "hole", 3.2));
            await File.WriteAllTextAsync(scadPath, code, new UTF8Encoding(false), ct);
            isTemp = true;
        }
        else throw new Miss("openscad requires path=<file.scad> or template=<enclosure|bracket|standoff>.");

        var outPath = BuildOut(map, scadPath, "", ".stl");
        if (isTemp && !map.ContainsKey("out"))
            outPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"{map["template"]}.stl");

        var cmd = new List<string> { "-o", outPath };
        if (map.TryGetValue("defs", out var defs) && !string.IsNullOrWhiteSpace(defs))
        {
            foreach (var d in defs.Split(';', StringSplitOptions.RemoveEmptyEntries))
                cmd.AddRange(new[] { "-D", d.Trim() });
        }
        cmd.Add(scadPath);

        try
        {
            var res = await RunProcessAsync(scadExe, cmd, TimeSpan.FromMinutes(3), ct);
            if (res.ExitCode != 0 || !File.Exists(outPath))
                throw new Miss($"OpenSCAD failed: {Tail(res.StdErr + "\n" + res.StdOut)}");
            var report = outPath.EndsWith(".stl", StringComparison.OrdinalIgnoreCase) ? " | " + MeshInspector.Inspect(outPath).Summary() : "";
            return $"Compiled OpenSCAD -> {outPath}{report}";
        }
        finally
        {
            if (isTemp) { try { if (File.Exists(scadPath)) File.Delete(scadPath); } catch { } }
        }
    }

    private static string RunCadTemplate(string args)
    {
        var map = ParseMap(args);
        var tpl = map.TryGetValue("template", out var t) ? t : map.TryGetValue("value", out var v) ? v : "enclosure";
        var code = ThreeDSnippetLib.GetOpenScadTemplate(tpl,
            GetDouble(map, "w", 80), GetDouble(map, "d", 50), GetDouble(map, "h", 28),
            GetDouble(map, "wall", 2.5), GetDouble(map, "hole", 3.2));
        var outPath = map.TryGetValue("out", out var custom) && !string.IsNullOrWhiteSpace(custom)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"{tpl}.scad");
        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, code, new UTF8Encoding(false));
        return $"Created parametric OpenSCAD template '{tpl}' -> {outPath}";
    }

    private static string RunUnityInfo(string args)
    {
        var map = ParseMap(args);
        var path = RequireDir(map, "unity_info");
        var info = UnityProjectInspector.Inspect(path);
        var pkgs = info.KeyPackages.Count > 0 ? string.Join(", ", info.KeyPackages) : "none detected";
        return $"Unity {info.EditorVersion} | Pipeline: {info.RenderPipeline} | Scenes: {info.SceneCount} | Scripts: {info.ScriptCount} | Packages: {pkgs}";
    }

    private static string RunUnityPackage(string args)
    {
        var map = ParseMap(args);
        var path = RequireDir(map, "unity_package");
        if (!map.TryGetValue("package", out var pkg) || string.IsNullOrWhiteSpace(pkg))
            throw new Miss("unity_package requires package=<com.unity.id> version=<ver>.");
        if (!map.TryGetValue("version", out var ver) || string.IsNullOrWhiteSpace(ver))
            throw new Miss("unity_package requires version=<semver>.");
        var manifest = UnityProjectInspector.UpsertPackage(path, pkg, ver);
        return $"Updated {manifest}: {pkg} = {ver}";
    }

    private static string RunUnityScript(string args)
    {
        var map = ParseMap(args);
        var path = RequireDir(map, "unity_script");
        if (!map.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
            throw new Miss("unity_script requires name=<ClassName> [template=monobehaviour|scriptable_object|editor_window|ci_build].");
        var tpl = map.TryGetValue("template", out var t) ? t : "monobehaviour";
        var isEditor = tpl.Contains("editor", StringComparison.OrdinalIgnoreCase) || tpl.Contains("build", StringComparison.OrdinalIgnoreCase);
        var folder = map.TryGetValue("folder", out var f) && !string.IsNullOrWhiteSpace(f) ? f : (isEditor ? @"Assets\Editor" : @"Assets\Scripts");
        var outDir = Path.Combine(path, folder);
        Directory.CreateDirectory(outDir);
        var outFile = Path.Combine(outDir, name.Trim() + (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? "" : ".cs"));
        bool overwrite = map.TryGetValue("overwrite", out var ov) && ov.Equals("true", StringComparison.OrdinalIgnoreCase);
        if (File.Exists(outFile) && !overwrite)
            throw new Miss($"Script already exists: {outFile} (pass overwrite=true to replace).");
        File.WriteAllText(outFile, UnityProjectInspector.GenerateScript(Path.GetFileNameWithoutExtension(outFile), tpl), new UTF8Encoding(false));
        return $"Created Unity C# script ({tpl}) -> {outFile}";
    }

    private static async Task<string> RunUnityBatchAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireDir(map, "unity_batch");
        if (!map.TryGetValue("method", out var method) || string.IsNullOrWhiteSpace(method))
            throw new Miss("unity_batch requires method=<Namespace.Class.StaticMethod>.");
        var info = UnityProjectInspector.Inspect(path);
        var unityExe = FindUnityEditor(info.EditorVersion)
            ?? throw new Miss($"Unity Editor ({info.EditorVersion}) not found under C:\\Program Files\\Unity\\Hub\\Editor.");
        var logFile = Path.Combine(Path.GetTempPath(), $"jarvis_unity_{Guid.NewGuid():N}.log");
        var cmd = new[] { "-batchmode", "-quit", "-projectPath", path, "-executeMethod", method, "-logFile", logFile };
        var res = await RunProcessAsync(unityExe, cmd, TimeSpan.FromMinutes(10), ct);
        return res.ExitCode == 0
            ? $"Unity batch '{method}' succeeded (log: {logFile})."
            : throw new Miss($"Unity batch '{method}' failed (exit {res.ExitCode}). Check log: {logFile}");
    }

    private static string RunUnrealInfo(string args)
    {
        var map = ParseMap(args);
        var path = map.TryGetValue("path", out var p) && !string.IsNullOrWhiteSpace(p)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(p))
            : throw new Miss("unreal_info requires path=<.uproject or folder>.");
        var info = UnrealProjectInspector.Inspect(path);
        var mods = info.Modules.Count > 0 ? string.Join(", ", info.Modules) : "Blueprint-only";
        var nanite = info.NaniteEnabled is { } n ? (n ? "on" : "off") : "default";
        var lumen = info.LumenEnabled is { } l ? (l ? "on" : "off") : "default";
        return $"UE {info.EngineAssociation}: {Path.GetFileName(info.UProjectPath)} | Modules: {mods} | PythonPlugin:{info.HasPythonPlugin} | EditorUtils:{info.HasEditorScriptingUtilities} | init_unreal.py:{info.HasInitUnrealPy} | Nanite:{nanite} Lumen:{lumen}";
    }

    private static async Task<string> RunUnrealPyAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss("unreal_py requires path=<.uproject> script=<file.py>.");
        if (!map.TryGetValue("script", out var s) || string.IsNullOrWhiteSpace(s))
            throw new Miss("unreal_py requires script=<file.py>.");
        var info = UnrealProjectInspector.Inspect(Environment.ExpandEnvironmentVariables(p));
        var script = Path.GetFullPath(Environment.ExpandEnvironmentVariables(s));
        if (!File.Exists(script)) throw new Miss($"Python script not found: {script}");
        var ueCmd = FindUnrealEditorCmd(info.EngineAssociation)
            ?? throw new Miss($"UnrealEditor-Cmd.exe ({info.EngineAssociation}) not found under C:\\Program Files\\Epic Games.");

        var cmd = new[] { info.UProjectPath, "-run=pythonscript", $"-script={script}", "-unattended", "-nullrhi" };
        var res = await RunProcessAsync(ueCmd, cmd, TimeSpan.FromMinutes(10), ct);
        return res.ExitCode == 0
            ? $"Executed UE Python script {Path.GetFileName(script)} on {Path.GetFileName(info.UProjectPath)}."
            : throw new Miss($"UE Python script failed (exit {res.ExitCode}): {Tail(res.StdErr + "\n" + res.StdOut)}");
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static Dictionary<string, string> ParseMap(string args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) { map.TryAdd("value", tok.Trim('"', '\'')); continue; }
            map[tok[..eq].Trim().ToLowerInvariant()] = tok[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return map;
    }

    private static string RequireFile(Dictionary<string, string> map, string action)
    {
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss($"{action} requires path=<file>.");
        p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
        if (!File.Exists(p)) throw new Miss($"File not found: {p}");
        return p;
    }

    private static string RequireDir(Dictionary<string, string> map, string action)
    {
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss($"{action} requires path=<project directory>.");
        p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
        if (!Directory.Exists(p)) throw new Miss($"Directory not found: {p}");
        return p;
    }

    private static string BuildOut(Dictionary<string, string> map, string inputPath, string suffix, string forcedExt)
    {
        if (map.TryGetValue("out", out var custom) && !string.IsNullOrWhiteSpace(custom))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom));
        if (map.TryGetValue("overwrite", out var ov) && ov.Equals("true", StringComparison.OrdinalIgnoreCase))
            return inputPath;
        var dir = Path.GetDirectoryName(inputPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        return Path.Combine(dir, $"{stem}{suffix}{forcedExt}");
    }

    private static double GetDouble(Dictionary<string, string> map, string key, double fallback) =>
        map.TryGetValue(key, out var val) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? d
            : fallback;

    private static string PyStr(string s) => JsonSerializer.Serialize(s ?? "");

    private static string Tail(string s, int max = 260)
    {
        var clean = (s ?? "").Trim();
        return clean.Length <= max ? clean : clean[^max..];
    }
}
