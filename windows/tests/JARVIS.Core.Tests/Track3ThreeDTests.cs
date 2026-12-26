using System.Text;
using System.Text.Json;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track3ThreeDTests
{
    [Fact]
    public void MeshInspector_ParsesBinaryStlAsciiStlObjGlbAndStep()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "jarvis_3d_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Binary STL (single right-triangle tetrahedron base).
            var binStl = Path.Combine(tempDir, "part.stl");
            using (var fs = File.Create(binStl))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(new byte[80]); // header
                bw.Write((uint)1);      // 1 triangle
                bw.Write(0f); bw.Write(0f); bw.Write(1f); // normal
                bw.Write(0f); bw.Write(0f); bw.Write(0f);
                bw.Write(10f); bw.Write(0f); bw.Write(0f);
                bw.Write(0f); bw.Write(20f); bw.Write(5f);
                bw.Write((ushort)0);
            }
            var rBin = MeshInspector.Inspect(binStl);
            Assert.Equal("STL (Binary)", rBin.Format);
            Assert.Equal(1, rBin.TriangleCount);
            Assert.Equal(10, rBin.SizeX, precision: 2);
            Assert.Equal(20, rBin.SizeY, precision: 2);
            Assert.Equal(5, rBin.SizeZ, precision: 2);
            Assert.NotNull(rBin.VolumeCm3);

            // 2. ASCII STL.
            var ascStl = Path.Combine(tempDir, "ascii.stl");
            File.WriteAllText(ascStl, """
                solid tri
                  facet normal 0 0 1
                    outer loop
                      vertex 0 0 0
                      vertex 4 0 0
                      vertex 0 3 2
                    endloop
                  endfacet
                endsolid tri
                """);
            var rAsc = MeshInspector.Inspect(ascStl);
            Assert.Equal("STL (ASCII)", rAsc.Format);
            Assert.Equal(1, rAsc.TriangleCount);
            Assert.Equal(3, rAsc.VertexCount);
            Assert.Equal(4, rAsc.SizeX, precision: 2);

            // 3. OBJ (quad face triangulates to 2 triangles).
            var objPath = Path.Combine(tempDir, "quad.obj");
            File.WriteAllText(objPath, """
                mtllib box.mtl
                o QuadObj
                v 0 0 0
                v 2 0 0
                v 2 3 0
                v 0 3 1
                f 1 2 3 4
                """);
            var rObj = MeshInspector.Inspect(objPath);
            Assert.Equal("OBJ", rObj.Format);
            Assert.Equal(4, rObj.VertexCount);
            Assert.Equal(2, rObj.TriangleCount);
            Assert.Contains("box.mtl", rObj.ExtraInfo);

            // 4. GLB v2.
            var glbPath = Path.Combine(tempDir, "model.glb");
            var gltfJson = """
                {
                  "asset": { "version": "2.0", "generator": "JARVIS Test" },
                  "scenes": [{}],
                  "nodes": [{}],
                  "meshes": [{ "name": "Hull" }],
                  "materials": [{}],
                  "animations": [{}],
                  "accessors": [{ "type": "VEC3", "count": 24, "min": [-1, 0, -2], "max": [1, 3, 2] }]
                }
                """;
            var jsonBytes = Encoding.UTF8.GetBytes(gltfJson);
            int paddedLen = (jsonBytes.Length + 3) & ~3;
            var chunk = new byte[paddedLen];
            Array.Fill(chunk, (byte)' ');
            Buffer.BlockCopy(jsonBytes, 0, chunk, 0, jsonBytes.Length);
            using (var fs = File.Create(glbPath))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(0x46546C67u); // glTF
                bw.Write(2u);          // version 2
                bw.Write((uint)(20 + paddedLen));
                bw.Write((uint)paddedLen);
                bw.Write(0x4E4F534Au); // JSON
                bw.Write(chunk);
            }
            var rGlb = MeshInspector.Inspect(glbPath);
            Assert.Equal("GLB v2", rGlb.Format);
            Assert.Equal(24, rGlb.VertexCount);
            Assert.Equal(2, rGlb.SizeX, precision: 2);
            Assert.Equal(3, rGlb.SizeY, precision: 2);
            Assert.Equal(4, rGlb.SizeZ, precision: 2);
            Assert.Contains("Hull", rGlb.ExtraInfo);
            Assert.Contains("Anims:1", rGlb.ExtraInfo);

            // 5. STEP.
            var stepPath = Path.Combine(tempDir, "housing.step");
            File.WriteAllText(stepPath, """
                ISO-10303-21;
                HEADER;
                FILE_NAME('Housing','2026-12-26',(''),(''),'','','');
                FILE_SCHEMA(('AP214'));
                ENDSEC;
                DATA;
                #1=PRODUCT('Housing','Housing','',(#2));
                #10=MANIFOLD_SOLID_BREP('Body',#11);
                #12=ADVANCED_FACE('',(#13),#14,.T.);
                #15=ADVANCED_FACE('',(#16),#17,.T.);
                ENDSEC;
                END-ISO-10303-21;
                """);
            var rStep = MeshInspector.Inspect(stepPath);
            Assert.Equal("STEP", rStep.Format);
            Assert.Contains("AP214", rStep.ExtraInfo);
            Assert.Contains("Solids: 1", rStep.ExtraInfo);
            Assert.Contains("Faces: 2", rStep.ExtraInfo);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void UnityAndUnrealInspectors_ReadProjectsAndUpsertManifest()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "jarvis_eng_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            // Unity project.
            var unityDir = Path.Combine(tempDir, "UnityProj");
            Directory.CreateDirectory(Path.Combine(unityDir, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(unityDir, "Packages"));
            Directory.CreateDirectory(Path.Combine(unityDir, "Assets", "Scenes"));
            Directory.CreateDirectory(Path.Combine(unityDir, "Assets", "Scripts"));
            File.WriteAllText(Path.Combine(unityDir, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 6000.0.25f1\n");
            File.WriteAllText(Path.Combine(unityDir, "Packages", "manifest.json"), """
                {
                  "dependencies": {
                    "com.unity.render-pipelines.universal": "17.0.3",
                    "com.unity.inputsystem": "1.11.2"
                  }
                }
                """);
            File.WriteAllText(Path.Combine(unityDir, "Assets", "Scenes", "Main.unity"), "");
            File.WriteAllText(Path.Combine(unityDir, "Assets", "Scripts", "Player.cs"), "");

            var uInfo = UnityProjectInspector.Inspect(unityDir);
            Assert.Equal("6000.0.25f1", uInfo.EditorVersion);
            Assert.Equal("URP", uInfo.RenderPipeline);
            Assert.Equal(1, uInfo.SceneCount);
            Assert.Equal(1, uInfo.ScriptCount);

            UnityProjectInspector.UpsertPackage(unityDir, "com.unity.cinemachine", "3.1.2");
            using var manifestDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(unityDir, "Packages", "manifest.json")));
            Assert.Equal("17.0.3", manifestDoc.RootElement.GetProperty("dependencies").GetProperty("com.unity.render-pipelines.universal").GetString());
            Assert.Equal("3.1.2", manifestDoc.RootElement.GetProperty("dependencies").GetProperty("com.unity.cinemachine").GetString());

            Assert.Contains("EditorWindow", UnityProjectInspector.GenerateScript("MyTool", "editor_window"));
            Assert.Contains("BuildPipeline.BuildPlayer", UnityProjectInspector.GenerateScript("Builder", "ci_build"));

            // Unreal project.
            var ueDir = Path.Combine(tempDir, "UEProj");
            Directory.CreateDirectory(Path.Combine(ueDir, "Config"));
            Directory.CreateDirectory(Path.Combine(ueDir, "Content", "Python"));
            File.WriteAllText(Path.Combine(ueDir, "MyGame.uproject"), """
                {
                  "FileVersion": 3,
                  "EngineAssociation": "5.5",
                  "Modules": [{ "Name": "MyGame", "Type": "Runtime" }],
                  "Plugins": [
                    { "Name": "PythonScriptPlugin", "Enabled": true },
                    { "Name": "EditorScriptingUtilities", "Enabled": true }
                  ]
                }
                """);
            File.WriteAllText(Path.Combine(ueDir, "Config", "DefaultEngine.ini"), "r.Nanite.ProjectEnabled=True\nr.DynamicGlobalIlluminationMethod=1\n");
            File.WriteAllText(Path.Combine(ueDir, "Content", "Python", "init_unreal.py"), "# init");

            var ueInfo = UnrealProjectInspector.Inspect(ueDir);
            Assert.Equal("5.5", ueInfo.EngineAssociation);
            Assert.True(ueInfo.HasPythonPlugin);
            Assert.True(ueInfo.HasEditorScriptingUtilities);
            Assert.True(ueInfo.HasInitUnrealPy);
            Assert.True(ueInfo.NaniteEnabled);
            Assert.True(ueInfo.LumenEnabled);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SnippetsPlaybooksSafetyAndConnectors_Track3()
    {
        Assert.NotNull(ThreeDSnippetLib.GetBlenderRecipe("export_glb"));
        Assert.NotNull(ThreeDSnippetLib.GetBlenderRecipe("export_fbx_unity"));
        Assert.Contains("wm.stl_export", ThreeDSnippetLib.GetBlenderRecipe("export_stl")!.Value.Code);
        Assert.Contains("cube([", ThreeDSnippetLib.GetOpenScadTemplate("enclosure", 90, 60, 30));
        Assert.Contains("cylinder(", ThreeDSnippetLib.GetOpenScadTemplate("standoff", hole: 3.2));

        Assert.Equal("blender", AppExpertise.DetectProfileKey("Blender", "blender.exe"));
        Assert.Equal("unity", AppExpertise.DetectProfileKey("Unity", "Unity.exe"));
        Assert.Equal("unreal", AppExpertise.DetectProfileKey("Unreal Editor", "UnrealEditor.exe"));
        Assert.Equal("cad", AppExpertise.DetectProfileKey("SOLIDWORKS", "SLDWORKS.exe"));
        Assert.Equal("cad", AppExpertise.DetectProfileKey("Autodesk Fusion", "Fusion360.exe"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("3d", "inspect", "path=a.stl"), null, null, "blender.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("3d", "blender_convert", "path=a.blend to=glb"), null, null, "blender.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("3d", "unity_info", "path=C:\\Game"), null, null, "Unity.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("3d", "blender_py", "path=a.blend script=b.py"), null, null, "blender.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("3d", "unity_batch", "path=C:\\Game method=Build.Run"), null, null, "Unity.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("3d", "unreal_py", "path=a.uproject script=b.py"), null, null, "UnrealEditor.exe"));

        var emptyHome = Path.Combine(Path.GetTempPath(), "jarvis_3dconn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyHome);
        try
        {
            var connectors = ConnectorCatalog.Discover(emptyHome);
            Assert.Contains(connectors, c => c.Id == "blender");
            Assert.Contains(connectors, c => c.Id == "cad");
            Assert.Contains(connectors, c => c.Id == "tripo");
            Assert.Equal("cad", ConnectorCatalog.SuggestForRequest("model a bracket in solidworks", connectors)?.Id);
            Assert.Equal("tripo", ConnectorCatalog.SuggestForRequest("generate 3d model of a robot", connectors)?.Id);
        }
        finally
        {
            try { Directory.Delete(emptyHome, recursive: true); } catch { }
        }
    }
}
