using Godot;
using System;
using NumVec3 = System.Numerics.Vector3;
using NumQuat = System.Numerics.Quaternion;

namespace GodotGvrm;

[GlobalClass]
[Tool]
public partial class GvrmAvatar : Node3D
{
    private const int TexWidth = 2048;
    private const float ShC0 = 0.28209479177387814f;

    public GvrmRig? Rig { get; private set; }
    public bool SkinEnabled { get; set; } = true;
    public bool UseSorting { get; set; } = true;

    private MultiMeshInstance3D? _splatNode;
    private ShaderMaterial? _material;
    private Image? _boneDqImg;
    private ImageTexture? _boneDqTex;
    private byte[] _boneDqBytes = [];
    private Image? _orderImg;
    private ImageTexture? _orderTex;
    private float[] _orderFloats = [];
    private byte[] _orderBytes = [];
    private float[] _blendedCenters = [];
    private float[] _depths = [];
    private readonly int[] _counts = new int[65536];
    private int _orderTexWidth;
    private int _orderTexHeight;


    private string _gvrmPath = "";
    private string _motionPath = "";
    private bool _playing = true;
    private bool _loop = true;
    private float _speed = 1f;
    private double _time;
    private MotionClip? _clip;

    /// <summary>Path to a .gvrm file (res:// or an absolute path). Set it in the inspector or from code.</summary>
    [Export(PropertyHint.File, "*.gvrm")]
    public string GvrmPath
    {
        get => _gvrmPath;
        set { _gvrmPath = value ?? ""; if (IsNodeReady()) Reload(); }
    }

    /// <summary>Optional motion: a Mixamo .fbx or a .vrma file.</summary>
    [Export(PropertyHint.File, "*.fbx,*.vrma,*.glb")]
    public string MotionPath
    {
        get => _motionPath;
        set { _motionPath = value ?? ""; if (IsNodeReady()) ReloadMotion(); }
    }

    [Export] public bool Playing { get => _playing; set => _playing = value; }
    [Export] public bool Loop { get => _loop; set => _loop = value; }
    [Export(PropertyHint.Range, "0,4,0.05")] public float Speed { get => _speed; set => _speed = value; }
    [Export] public bool SkinEnabledExport { get => SkinEnabled; set => SkinEnabled = value; }

    public double MotionTime => _time;
    public double MotionDuration => _clip?.Duration ?? 0.0;
    public MotionClip? Clip => _clip;
    public string LastError { get; private set; } = "";

    public override void _Ready()
    {
        Reload();
    }

    private static string Resolve(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return "";
        if (p.StartsWith("res://") || p.StartsWith("user://")) return ProjectSettings.GlobalizePath(p);
        return p;
    }

    /// <summary>Loads (or reloads) the avatar named by GvrmPath and its motion.</summary>
    public void Reload()
    {
        LastError = "";
        string full = Resolve(_gvrmPath);
        if (full.Length == 0) return;
        try
        {
            if (!System.IO.File.Exists(full)) { LastError = "File not found: " + _gvrmPath; GD.PushWarning("GvrmAvatar: " + LastError); return; }
            LoadGvrm(full);
            ReloadMotion();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            GD.PushError("GvrmAvatar: could not load " + _gvrmPath + ": " + ex.Message);
        }
    }

    public void ReloadMotion()
    {
        _clip = null;
        _time = 0;
        string full = Resolve(_motionPath);
        if (full.Length == 0 || Rig == null) return;
        try
        {
            if (!System.IO.File.Exists(full)) { LastError = "Motion not found: " + _motionPath; GD.PushWarning("GvrmAvatar: " + LastError); return; }
            _clip = new MotionClip(System.IO.File.ReadAllBytes(full));
            ApplyMotion();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            GD.PushError("GvrmAvatar: could not load motion " + _motionPath + ": " + ex.Message);
        }
    }

    /// <summary>Sets the motion time in seconds and poses the avatar.</summary>
    public void Seek(double t)
    {
        _time = t;
        ApplyMotion();
    }

    /// <summary>Back to the bind pose with no motion applied.</summary>
    public void ClearMotion()
    {
        _clip = null;
        _motionPath = "";
        if (Rig == null) return;
        Rig.Skeleton.ResetNormalizedPose();
        Rig.Update();
    }

    private void ApplyMotion()
    {
        if (Rig == null || _clip == null) return;
        double dur = Math.Max(_clip.Duration, 1e-6);
        double t = _loop ? ((_time % dur) + dur) % dur : Math.Clamp(_time, 0, dur);
        Rig.Skeleton.ResetNormalizedPose();
        _clip.Apply(Rig.Skeleton, t);
        Rig.Update();
    }

    public void LoadGvrm(string path)
    {
        if (_splatNode != null)
        {
            _splatNode.QueueFree();
            _splatNode = null;
        }

        var file = GvrmFile.Load(path);
        Rig = new GvrmRig(file);
        var sp = file.Splats;
        int n = sp.Count;

        // MultiMeshInstance3D rotated half-turn about +Y to map SPZ RUB -> glTF/Godot LUF (+Z forward)
        _splatNode = new MultiMeshInstance3D
        {
            Name = "Splats",
            Rotation = new Vector3(0f, MathF.PI, 0f),
            ExtraCullMargin = 16384f,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = GvrmSplatMesh.BuildBaseMesh(),
            InstanceCount = (n + GvrmSplatMesh.SplatsPerInstance - 1) / GvrmSplatMesh.SplatsPerInstance,
        };
        for (int i = 0; i < mm.InstanceCount; i++)
            mm.SetInstanceTransform(i, Transform3D.Identity);
        _splatNode.Multimesh = mm;

        // 1. splat_core (RGBA32F, 3 texels/splat)
        int coreTexels = n * 3;
        int coreH = (coreTexels + TexWidth - 1) / TexWidth;
        var coreFloats = new float[TexWidth * coreH * 4];
        for (int i = 0; i < n; i++)
        {
            var scale = new NumVec3(sp.Scales[i * 3], sp.Scales[i * 3 + 1], sp.Scales[i * 3 + 2]);
            var rot = new NumQuat(sp.Rotations[i * 4], sp.Rotations[i * 4 + 1], sp.Rotations[i * 4 + 2], sp.Rotations[i * 4 + 3]);
            var cov = GvrmMath.BuildCovariance3D(scale, rot);
            int b = i * 12;
            coreFloats[b + 0] = sp.Positions[i * 3 + 0];
            coreFloats[b + 1] = sp.Positions[i * 3 + 1];
            coreFloats[b + 2] = sp.Positions[i * 3 + 2];
            coreFloats[b + 3] = 0f;
            coreFloats[b + 4] = cov[0];
            coreFloats[b + 5] = cov[1];
            coreFloats[b + 6] = cov[2];
            coreFloats[b + 7] = cov[3];
            coreFloats[b + 8] = cov[4];
            coreFloats[b + 9] = cov[5];
            coreFloats[b + 10] = sp.Colors[i * 4 + 3];
            coreFloats[b + 11] = 0f;
        }
        var coreTex = CreateFloatTexture(TexWidth, coreH, Image.Format.Rgbaf, coreFloats);

        // 2. splat_sh (RGBA16F, 12 texels/splat = 48 floats)
        int shTexels = n * 12;
        int shH = (shTexels + TexWidth - 1) / TexWidth;
        var shHalfBytes = new byte[TexWidth * shH * 8];
        int shPerSplatBytes = ((sp.ShDegree + 1) * (sp.ShDegree + 1) - 1) * 3;
        int shCoefCount = Math.Min(15, shPerSplatBytes / 3);
        var tmpSh = new ushort[48];
        for (int i = 0; i < n; i++)
        {
            Array.Clear(tmpSh, 0, 48);
            // DC SH0 = (color_srgb - 0.5) / SH_C0
            tmpSh[0] = BitConverter.HalfToUInt16Bits((Half)((sp.Colors[i * 4 + 0] - 0.5f) / ShC0));
            tmpSh[1] = BitConverter.HalfToUInt16Bits((Half)((sp.Colors[i * 4 + 1] - 0.5f) / ShC0));
            tmpSh[2] = BitConverter.HalfToUInt16Bits((Half)((sp.Colors[i * 4 + 2] - 0.5f) / ShC0));
            int srcOff = i * shPerSplatBytes;
            for (int c = 0; c < shCoefCount; c++)
            {
                int dst = (c + 1) * 3;
                tmpSh[dst + 0] = BitConverter.HalfToUInt16Bits((Half)((sp.ShBytes[srcOff + c * 3 + 0] - 128) / 128f));
                tmpSh[dst + 1] = BitConverter.HalfToUInt16Bits((Half)((sp.ShBytes[srcOff + c * 3 + 1] - 128) / 128f));
                tmpSh[dst + 2] = BitConverter.HalfToUInt16Bits((Half)((sp.ShBytes[srcOff + c * 3 + 2] - 128) / 128f));
            }
            Buffer.BlockCopy(tmpSh, 0, shHalfBytes, i * 96, 96);
        }
        var shImg = Image.CreateFromData(TexWidth, shH, false, Image.Format.Rgbah, shHalfBytes);
        var shTex = ImageTexture.CreateFromImage(shImg);

        // 3. splat_skin (RGBA32F, 2 texels/splat)
        int skinTexels = n * 2;
        int skinH = (skinTexels + TexWidth - 1) / TexWidth;
        var skinFloats = new float[TexWidth * skinH * 4];
        for (int i = 0; i < n; i++)
        {
            int b = i * 8;
            skinFloats[b + 0] = file.SkinJoints[i * 4 + 0];
            skinFloats[b + 1] = file.SkinJoints[i * 4 + 1];
            skinFloats[b + 2] = file.SkinJoints[i * 4 + 2];
            skinFloats[b + 3] = file.SkinJoints[i * 4 + 3];
            skinFloats[b + 4] = file.SkinWeights[i * 4 + 0] * (1f / 255f);
            skinFloats[b + 5] = file.SkinWeights[i * 4 + 1] * (1f / 255f);
            skinFloats[b + 6] = file.SkinWeights[i * 4 + 2] * (1f / 255f);
            skinFloats[b + 7] = file.SkinWeights[i * 4 + 3] * (1f / 255f);
        }
        var skinTex = CreateFloatTexture(TexWidth, skinH, Image.Format.Rgbaf, skinFloats);

        // 4. bone_dq (RGBA32F, jointCount*2 x 1)
        int dqW = Math.Max(2, Rig.JointCount * 2);
        _boneDqBytes = new byte[dqW * 16];
        Buffer.BlockCopy(Rig.DualQuaternions, 0, _boneDqBytes, 0, Rig.DualQuaternions.Length * 4);
        _boneDqImg = Image.CreateFromData(dqW, 1, false, Image.Format.Rgbaf, _boneDqBytes);
        _boneDqTex = ImageTexture.CreateFromImage(_boneDqImg);

        // 5. order_data (RF)
        _orderTexWidth = TexWidth;
        _orderTexHeight = Math.Max(1, (n + TexWidth - 1) / TexWidth);
        _orderFloats = new float[_orderTexWidth * _orderTexHeight];
        for (int i = 0; i < n; i++) _orderFloats[i] = i;
        _orderBytes = new byte[_orderFloats.Length * 4];
        Buffer.BlockCopy(_orderFloats, 0, _orderBytes, 0, _orderBytes.Length);
        _orderImg = Image.CreateFromData(_orderTexWidth, _orderTexHeight, false, Image.Format.Rf, _orderBytes);
        _orderTex = ImageTexture.CreateFromImage(_orderImg);

        _blendedCenters = new float[n * 3];
        _depths = new float[n];

        var shader = GD.Load<Shader>("res://addons/godot_gvrm/Shaders/gaussian_gvrm.gdshader");
        _material = new ShaderMaterial { Shader = shader };
        _material.SetShaderParameter("splat_core", coreTex);
        _material.SetShaderParameter("core_width", TexWidth);
        _material.SetShaderParameter("splat_sh", shTex);
        _material.SetShaderParameter("sh_width", TexWidth);
        _material.SetShaderParameter("splat_skin", skinTex);
        _material.SetShaderParameter("skin_width", TexWidth);
        _material.SetShaderParameter("bone_dq", _boneDqTex);
        _material.SetShaderParameter("order_data", _orderTex);
        _material.SetShaderParameter("order_width", _orderTexWidth);
        _material.SetShaderParameter("point_count", n);
        _material.SetShaderParameter("sh_degree", sp.ShDegree);
        _material.SetShaderParameter("aa_compensation", sp.Antialiased);
        _material.SetShaderParameter("skin_enabled", SkinEnabled);
        _material.SetShaderParameter("use_order", UseSorting);

        _splatNode.MaterialOverride = _material;
        AddChild(_splatNode);
        SyncToGpu(null);
    }

    public void SyncToGpu(Camera3D? cam)
    {
        if (Rig == null || _material == null || _splatNode == null || _boneDqTex == null || _orderTex == null) return;

        // Upload dual quaternions
        Buffer.BlockCopy(Rig.DualQuaternions, 0, _boneDqBytes, 0, Rig.DualQuaternions.Length * 4);
        _boneDqImg!.SetData(Rig.JointCount * 2, 1, false, Image.Format.Rgbaf, _boneDqBytes);
        _boneDqTex.Update(_boneDqImg);

        _material.SetShaderParameter("skin_enabled", SkinEnabled);
        _material.SetShaderParameter("use_order", UseSorting && cam != null);

        if (UseSorting && cam != null)
        {
            int n = Rig.File.Splats.Count;
            float[] pts;
            if (SkinEnabled)
            {
                Rig.BlendCentres(_blendedCenters);
                pts = _blendedCenters;
            }
            else
            {
                pts = Rig.File.Splats.Positions;
            }

            // Godot camera looks down -Z, so Basis.Z points BACK toward camera.
            // Ascending dot(pos, camZLocal) = farthest from camera first (back-to-front).
            var camZWorld = cam.GlobalTransform.Basis.Z;
            var invSplatBasis = _splatNode.GlobalTransform.Basis.Inverse();
            var camZLocal = (invSplatBasis * camZWorld).Normalized();
            float cx = camZLocal.X, cy = camZLocal.Y, cz = camZLocal.Z;

            float minD = float.MaxValue, maxD = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                float d = pts[i * 3] * cx + pts[i * 3 + 1] * cy + pts[i * 3 + 2] * cz;
                _depths[i] = d;
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }

            Array.Clear(_counts, 0, 65536);
            float scale = maxD > minD ? 65535f / (maxD - minD) : 0f;
            for (int i = 0; i < n; i++)
            {
                int b = Math.Clamp((int)((_depths[i] - minD) * scale), 0, 65535);
                _counts[b]++;
            }
            int sum = 0;
            for (int b = 0; b < 65536; b++)
            {
                int c = _counts[b];
                _counts[b] = sum;
                sum += c;
            }
            for (int i = 0; i < n; i++)
            {
                int b = Math.Clamp((int)((_depths[i] - minD) * scale), 0, 65535);
                _orderFloats[_counts[b]++] = i;
            }

            Buffer.BlockCopy(_orderFloats, 0, _orderBytes, 0, _orderBytes.Length);
            _orderImg!.SetData(_orderTexWidth, _orderTexHeight, false, Image.Format.Rf, _orderBytes);
            _orderTex.Update(_orderImg);
        }
    }

    public override void _Process(double delta)
    {
        if (Rig == null) return;
        if (_clip != null && _playing)
        {
            _time += delta * _speed;
            ApplyMotion();
        }
        SyncToGpu(GetViewport()?.GetCamera3D());
    }

    private static ImageTexture CreateFloatTexture(int w, int h, Image.Format fmt, float[] floats)
    {
        var bytes = new byte[floats.Length * 4];
        Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
        var img = Image.CreateFromData(w, h, false, fmt, bytes);
        return ImageTexture.CreateFromImage(img);
    }
}
