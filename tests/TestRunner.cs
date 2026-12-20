using Godot;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace GodotGvrm.Tests;

public partial class TestRunner : Node3D
{
    private Camera3D _cam = null!;
    private WorldEnvironment _env = null!;

    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        string filter = args.FirstOrDefault(a => a.StartsWith("--test="))?.Substring(7) ?? "all";
        GD.Print($"[TestRunner] Running test filter: {filter}");

        int exitCode = 0;
        try
        {
            if (filter == "smoke" || filter == "all")
            {
                string samplePath = ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm");
                if (File.Exists(samplePath))
                    GD.Print($"PASS: HarnessSmoke (avatar.gvrm found, {new FileInfo(samplePath).Length} bytes)");
                else { GD.Print("FAIL: HarnessSmoke"); exitCode = 1; }
            }
            if (filter == "job1" || filter == "all")
            {
                if (!RunJob1Parse()) exitCode = 1;
            }
            if (filter == "diag")
            {
                var d = GvrmFile.Load(ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm"));
                var rig = new GvrmRig(d);
                for (int j = 0; j < d.Joints.Length; j++)
                {
                    var m = rig.Motions[j];
                    float ang = 2f * MathF.Acos(Math.Clamp(MathF.Abs(m.Q.W), 0f, 1f)) * 180f / MathF.PI;
                    if (ang > 1f || m.T.Length() > 0.05f || d.Joints[j].Name.Contains("Arm") || d.Joints[j].Name.Contains("Hand"))
                        GD.Print($"  joint[{j}] {d.Joints[j].Name} (node={d.Joints[j].Node}): ang={ang:F1}deg q=({m.Q.X:F3},{m.Q.Y:F3},{m.Q.Z:F3},{m.Q.W:F3}) t=({m.T.X:F3},{m.T.Y:F3},{m.T.Z:F3})");
                }
                // Check skin joint distribution
                var counts = new int[d.Joints.Length];
                for (int i = 0; i < d.Splats.Count; i++) counts[d.SkinJoints[i * 4]]++;
                GD.Print("Top skinned joints (slot 0):");
                for (int j = 0; j < d.Joints.Length; j++)
                    if (counts[j] > 500) GD.Print($"  joint[{j}] {d.Joints[j].Name}: {counts[j]} splats");
            }
            if (filter == "job2" || filter == "all")
            {
                if (!RunJob2Skeleton()) exitCode = 1;
            }
            if (filter == "job3" || filter == "job4" || filter == "job5" || filter == "render" || filter == "all")
            {
                SetupRenderScene();
                if (filter == "job3" || filter == "render" || filter == "all")
                {
                    if (!await RunJob3StaticRender()) exitCode = 1;
                }
                if (filter == "job4" || filter == "render" || filter == "all")
                {
                    if (!await RunJob4Skinning()) exitCode = 1;
                }
                if (filter == "job5" || filter == "render" || filter == "all")
                {
                    if (!await RunJob5Animation()) exitCode = 1;
                }
            }
        }
        catch (Exception ex)
        {
            GD.Print($"FAIL: Unhandled exception: {ex}");
            exitCode = 1;
        }

        GetTree().Quit(exitCode);
    }

    private void SetupRenderScene()
    {
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0f, 0f, 0f, 1f),
            TonemapMode = Godot.Environment.ToneMapper.Linear,
        };
        _env = new WorldEnvironment { Environment = env };
        AddChild(_env);

        _cam = new Camera3D
        {
            Fov = 45f,
            Near = 0.05f,
            Far = 100f,
            Current = true,
        };
        AddChild(_cam);
        // Exact match to three-gvrm demo camera: distance=3.2, pos=(0, 0.87+3.2*0.07=1.094, 3.2), target=(0, 0.87, 0)
        _cam.LookAtFromPosition(new Vector3(0f, 1.094f, 3.2f), new Vector3(0f, 0.87f, 0f), Vector3.Up);
    }

    private async Task<Image> CaptureFrameAsync(string outRelPath)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var img = GetViewport().GetTexture().GetImage();
        string full = ProjectSettings.GlobalizePath(outRelPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        img.SavePng(full);
        return img;
    }

    private static (float nonBlackRatio, float meanLuma, int minY, int maxY) AnalyzeImage(Image img)
    {
        int w = img.GetWidth(), h = img.GetHeight();
        int nonBlack = 0, minY = h, maxY = -1;
        double sumLuma = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var c = img.GetPixel(x, y);
                float luma = 0.299f * c.R + 0.587f * c.G + 0.114f * c.B;
                sumLuma += luma;
                if (luma > 0.02f)
                {
                    nonBlack++;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        return ((float)nonBlack / (w * h), (float)(sumLuma / (w * h)), minY, maxY);
    }

    private static float MeanAbsDiffRegion(Image a, Image b, int y0, int y1)
    {
        int w = a.GetWidth();
        double sum = 0;
        int count = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var ca = a.GetPixel(x, y);
                var cb = b.GetPixel(x, y);
                sum += (MathF.Abs(ca.R - cb.R) + MathF.Abs(ca.G - cb.G) + MathF.Abs(ca.B - cb.B)) / 3f;
                count++;
            }
        }
        return (float)(sum / Math.Max(1, count)) * 255f;
    }

    private static bool RunJob1Parse()
    {
        string samplePath = ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm");
        var data = GvrmFile.Load(samplePath);
        var sp = data.Splats;
        if (sp.Count != 76214) { GD.Print($"FAIL: Test01_Parse (expected 76214 splats, got {sp.Count})"); return false; }
        if (sp.ShDegree < 0 || sp.ShDegree > 3) { GD.Print($"FAIL: Test01_Parse (bad ShDegree {sp.ShDegree})"); return false; }

        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < sp.Count; i++)
        {
            float x = sp.Positions[i * 3], y = sp.Positions[i * 3 + 1], z = sp.Positions[i * 3 + 2];
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) { GD.Print($"FAIL: Test01_Parse (non-finite pos at {i})"); return false; }
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            for (int k = 0; k < 4; k++)
                if (data.SkinJoints[i * 4 + k] >= data.Joints.Length) { GD.Print($"FAIL: Test01_Parse (joint out of range at {i})"); return false; }
            int wsum = data.SkinWeights[i * 4] + data.SkinWeights[i * 4 + 1] + data.SkinWeights[i * 4 + 2] + data.SkinWeights[i * 4 + 3];
            if (wsum < 250 || wsum > 260) { GD.Print($"FAIL: Test01_Parse (weight sum {wsum} at {i})"); return false; }
        }
        float height = maxY - minY;
        if (height < 1.2f || height > 2.4f) { GD.Print($"FAIL: Test01_Parse (unexpected height {height:F3}m)"); return false; }

        string[] reqBones = ["hips", "spine", "head", "leftUpperArm", "rightUpperArm", "leftUpperLeg", "rightUpperLeg"];
        foreach (var b in reqBones)
            if (!data.Humanoid.ContainsKey(b)) { GD.Print($"FAIL: Test01_Parse (missing humanoid bone {b})"); return false; }

        GD.Print($"PASS: Test01_Parse (splats={sp.Count}, shDeg={sp.ShDegree}, aa={sp.Antialiased}, height={height:F3}m, joints={data.Joints.Length}, helpers={data.Helpers.Length}, humanoid={data.Humanoid.Count})");

        string icePath = ProjectSettings.GlobalizePath("res://test_assets/avatar2.gvrm");
        if (File.Exists(icePath))
        {
            var ice = GvrmFile.Load(icePath);
            GD.Print($"PASS: Test01_Parse_SecondAvatar (splats={ice.Splats.Count}, shDeg={ice.Splats.ShDegree}, aa={ice.Splats.Antialiased}, joints={ice.Joints.Length}, helpers={ice.Helpers.Length})");
        }
        return true;
    }

    private static bool RunJob2Skeleton()
    {
        string samplePath = ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm");
        var data = GvrmFile.Load(samplePath);
        var rig = new GvrmRig(data);

        for (int j = 0; j < data.Joints.Length; j++)
        {
            float rx = rig.DualQuaternions[j * 8], ry = rig.DualQuaternions[j * 8 + 1], rz = rig.DualQuaternions[j * 8 + 2], rw = rig.DualQuaternions[j * 8 + 3];
            float len = MathF.Sqrt(rx * rx + ry * ry + rz * rz + rw * rw);
            if (!float.IsFinite(len) || MathF.Abs(len - 1f) > 1e-3f) { GD.Print($"FAIL: Test02_Skeleton (joint {j} norm {len})"); return false; }
        }

        var handBefore = rig.BonePosition("leftHand");
        var q60 = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, MathF.PI / 3f);
        rig.Skeleton.SetNormalizedRotation("leftUpperArm", q60);
        rig.Update();
        var handAfter = rig.BonePosition("leftHand");
        float handDist = System.Numerics.Vector3.Distance(handBefore, handAfter);
        if (handDist < 0.15f) { GD.Print($"FAIL: Test02_Skeleton (leftHand moved only {handDist:F4}m)"); return false; }

        int testJ = Array.FindIndex(data.Joints, jt => jt.Name == "leftUpperArm");
        var r = new System.Numerics.Quaternion(rig.DualQuaternions[testJ * 8], rig.DualQuaternions[testJ * 8 + 1], rig.DualQuaternions[testJ * 8 + 2], rig.DualQuaternions[testJ * 8 + 3]);
        var d = new System.Numerics.Quaternion(rig.DualQuaternions[testJ * 8 + 4], rig.DualQuaternions[testJ * 8 + 5], rig.DualQuaternions[testJ * 8 + 6], rig.DualQuaternions[testJ * 8 + 7]);
        var tDq = GvrmMath.QMul(d, GvrmMath.QInv(r));
        var tVec = new System.Numerics.Vector3(tDq.X * 2f, tDq.Y * 2f, tDq.Z * 2f);
        var pSplat = new System.Numerics.Vector3(0.25f, 1.35f, 0.05f);
        var pFromDq = GvrmMath.QRot(r, pSplat) + tVec;
        var pAvatar = GvrmMath.QRot(data.PlaceRotation, pSplat) + data.PlaceTranslation;
        var mArm = rig.Motions[testJ];
        var pExpected = GvrmMath.QRot(GvrmMath.QInv(data.PlaceRotation), (GvrmMath.QRot(mArm.Q, pAvatar) + mArm.T) - data.PlaceTranslation);
        float dqErr = System.Numerics.Vector3.Distance(pFromDq, pExpected);
        if (dqErr > 1e-4f) { GD.Print($"FAIL: Test02_Skeleton (DQ err {dqErr:E2}m)"); return false; }

        float maxHelperAngle = 0f;
        foreach (var h in data.Helpers)
        {
            var qh = rig.Motions[h.Joint].Q;
            float ang = 2f * MathF.Acos(Math.Clamp(MathF.Abs(qh.W), 0f, 1f));
            if (ang > maxHelperAngle) maxHelperAngle = ang;
        }
        GD.Print($"PASS: Test02_Skeleton (handMoved={handDist:F3}m, dqErr={dqErr:E2}m, helpers={data.Helpers.Length}, maxHelperAngle={maxHelperAngle * 180f / MathF.PI:F1}deg)");
        return true;
    }

    private async Task<bool> RunJob3StaticRender()
    {
        var avatar = new GvrmAvatar();
        AddChild(avatar);
        avatar.SkinEnabled = false;
        avatar.LoadGvrm(ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm"));
        avatar.SyncToGpu(_cam);

        var img = await CaptureFrameAsync("res://test_out/job3_static_bind.png");
        var (ratio, luma, minY, maxY) = AnalyzeImage(img);
        avatar.QueueFree();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        if (ratio < 0.03f || ratio > 0.70f || maxY - minY < 150)
        {
            GD.Print($"FAIL: Test03_StaticRender (nonBlack={ratio:P1}, luma={luma:F3}, ySpan={minY}..{maxY})");
            return false;
        }
        GD.Print($"PASS: Test03_StaticRender (nonBlack={ratio:P1}, luma={luma:F3}, ySpan={minY}..{maxY})");

        // Also render second avatar if present
        string icePath = ProjectSettings.GlobalizePath("res://test_assets/avatar2.gvrm");
        if (File.Exists(icePath))
        {
            var iceAvatar = new GvrmAvatar();
            AddChild(iceAvatar);
            iceAvatar.SkinEnabled = false;
            iceAvatar.LoadGvrm(icePath);
            iceAvatar.SyncToGpu(_cam);
            var iceImg = await CaptureFrameAsync("res://test_out/job3_second_bind.png");
            var (ir, il, imin, imax) = AnalyzeImage(iceImg);
            iceAvatar.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (ir < 0.02f || ir > 0.75f)
                GD.Print($"FAIL: Test03_StaticRender_SecondAvatar (nonBlack={ir:P1}, luma={il:F3}, ySpan={imin}..{imax})");
            else
                GD.Print($"PASS: Test03_StaticRender_SecondAvatar (nonBlack={ir:P1}, luma={il:F3}, ySpan={imin}..{imax})");
        }
        return true;
    }

    private async Task<bool> RunJob4Skinning()
    {
        var avatar = new GvrmAvatar();
        AddChild(avatar);
        avatar.SkinEnabled = true;
        avatar.LoadGvrm(ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm"));
        // T-pose (normalized rest pose)
        avatar.Rig!.Skeleton.ResetNormalizedPose();
        avatar.Rig.Update();
        avatar.SyncToGpu(_cam);
        var imgT = await CaptureFrameAsync("res://test_out/job4_tpose.png");

        // Raised arms wave pose
        avatar.Rig.Skeleton.SetNormalizedRotation("leftUpperArm", System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, 1.1f));
        avatar.Rig.Skeleton.SetNormalizedRotation("rightUpperArm", System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitZ, -1.1f));
        avatar.Rig.Skeleton.SetNormalizedRotation("leftLowerArm", System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, 0.7f));
        avatar.Rig.Update();
        avatar.SyncToGpu(_cam);
        var imgP = await CaptureFrameAsync("res://test_out/job4_posed.png");

        int h = imgT.GetHeight();
        float upperDiff = MeanAbsDiffRegion(imgT, imgP, 0, h / 2);
        float lowerDiff = MeanAbsDiffRegion(imgT, imgP, (h * 3) / 4, h);
        avatar.QueueFree();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        if (upperDiff < 2.0f || lowerDiff > 5.0f)
        {
            GD.Print($"FAIL: Test04_Skinning (upperDiff={upperDiff:F2}/255, lowerDiff={lowerDiff:F2}/255)");
            return false;
        }
        GD.Print($"PASS: Test04_Skinning (upperDiff={upperDiff:F2}/255, lowerDiff={lowerDiff:F2}/255)");
        return true;
    }

    private async Task<bool> RunJob5Animation()
    {
        string fbxPath = ProjectSettings.GlobalizePath("res://test_assets/dance.fbx");
        var clip = new MotionClip(File.ReadAllBytes(fbxPath));
        if (clip.Duration <= 0.1)
        {
            GD.Print($"FAIL: Test05_Animation (invalid duration {clip.Duration})");
            return false;
        }

        var avatar = new GvrmAvatar();
        AddChild(avatar);
        avatar.SkinEnabled = true;
        avatar.LoadGvrm(ProjectSettings.GlobalizePath("res://test_assets/avatar.gvrm"));

        double[] times = [0.5, 0.85, 1.2, 1.5];
        var imgs = new Image[times.Length];
        for (int i = 0; i < times.Length; i++)
        {
            avatar.Rig!.Skeleton.ResetNormalizedPose();
            clip.Apply(avatar.Rig.Skeleton, times[i]);
            avatar.Rig.Update();
            avatar.SyncToGpu(_cam);
            imgs[i] = await CaptureFrameAsync($"res://test_out/job5_anim_t{i}.png");
        }
        avatar.Rig!.Skeleton.ResetNormalizedPose();
        clip.Apply(avatar.Rig.Skeleton, 1.0);
        avatar.Rig.Update();
        avatar.SyncToGpu(_cam);
        await CaptureFrameAsync("res://test_out/job5_anim_t10.png");
        avatar.QueueFree();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        float diff01 = MeanAbsDiffRegion(imgs[0], imgs[1], 0, imgs[0].GetHeight());
        float diff12 = MeanAbsDiffRegion(imgs[1], imgs[2], 0, imgs[1].GetHeight());
        float diff23 = MeanAbsDiffRegion(imgs[2], imgs[3], 0, imgs[2].GetHeight());

        // Also animate second avatar at t=0.5s
        string icePath = ProjectSettings.GlobalizePath("res://test_assets/avatar2.gvrm");
        if (File.Exists(icePath))
        {
            var iceAvatar = new GvrmAvatar();
            AddChild(iceAvatar);
            iceAvatar.SkinEnabled = true;
            iceAvatar.LoadGvrm(icePath);
            clip.Apply(iceAvatar.Rig!.Skeleton, 0.5);
            iceAvatar.Rig.Update();
            iceAvatar.SyncToGpu(_cam);
            await CaptureFrameAsync("res://test_out/job5_second_anim_t05.png");
            iceAvatar.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (diff01 < 1.0f || diff12 < 1.0f || diff23 < 1.0f)
        {
            GD.Print($"FAIL: Test05_Animation (duration={clip.Duration:F2}s, frameDiffs={diff01:F2},{diff12:F2},{diff23:F2})");
            return false;
        }
        GD.Print($"PASS: Test05_Animation (duration={clip.Duration:F2}s, frameDiffs={diff01:F2},{diff12:F2},{diff23:F2})");
        return true;
    }
}

