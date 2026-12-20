// Animated Gaussian Splatting shader for .gvrm avatars in Godot 4.
// Raster projection math derived from GDGS (MIT, ReconWorldLab/godot-gaussian-splatting);
// dual-quaternion skinning and SH view-direction rotation derived from naruya/gvrm (MIT).

shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_mix, shadows_disabled, fog_disabled, specular_disabled, ambient_light_disabled;

uniform sampler2D splat_core : filter_nearest, repeat_disable;
uniform int core_width = 1;
uniform sampler2D splat_sh : filter_nearest, repeat_disable;
uniform int sh_width = 1;
uniform sampler2D splat_skin : filter_nearest, repeat_disable;
uniform int skin_width = 1;
uniform sampler2D bone_dq : filter_nearest, repeat_disable;
uniform sampler2D order_data : filter_nearest, repeat_disable;
uniform int order_width = 1;
uniform int point_count = 0;
uniform int sh_degree = 3;
uniform bool use_order = true;
uniform bool skin_enabled = true;
uniform bool aa_compensation = true;
uniform float quad_extent = 3.0;
uniform float alpha_cutoff = 0.00392;

const int SPLATS_PER_INSTANCE = 128;
const int CORE_TEXELS_PER_SPLAT = 3;
const int SH_TEXELS_PER_SPLAT = 12;
const int SKIN_TEXELS_PER_SPLAT = 2;

const float SH_C0 = 0.28209479177387814;
const float SH_C1 = 0.4886025119029199;
const float SH_C2_0 = 1.0925484305920792;
const float SH_C2_1 = 1.0925484305920792;
const float SH_C2_2 = 0.31539156525252005;
const float SH_C2_3 = 1.0925484305920792;
const float SH_C2_4 = 0.5462742152960396;
const float SH_C3_0 = 0.5900435899266435;
const float SH_C3_1 = 2.890611442640554;
const float SH_C3_2 = 0.4570457994644658;
const float SH_C3_3 = 0.3731763325901154;
const float SH_C3_4 = 0.4570457994644658;
const float SH_C3_5 = 1.445305721320277;
const float SH_C3_6 = 0.5900435899266435;

varying flat vec4 v_color;
varying vec2 v_t;

vec4 qmul(vec4 a, vec4 b) {
	return vec4(
		a.w * b.xyz + b.w * a.xyz + cross(a.xyz, b.xyz),
		a.w * b.w - dot(a.xyz, b.xyz)
	);
}

vec3 qrot(vec4 q, vec3 v) {
	vec3 t = 2.0 * cross(q.xyz, v);
	return v + q.w * t + cross(q.xyz, t);
}

// Column-major mat3 for right-handed unit quaternion q = (x, y, z, w)
mat3 quat_to_mat3(vec4 q) {
	float x = q.x, y = q.y, z = q.z, w = q.w;
	float xx = x * x, yy = y * y, zz = z * z;
	float xy = x * y, xz = x * z, yz = y * z;
	float wx = w * x, wy = w * y, wz = w * z;
	return mat3(
		vec3(1.0 - 2.0 * (yy + zz), 2.0 * (xy + wz),         2.0 * (xz - wy)),
		vec3(2.0 * (xy - wz),       1.0 - 2.0 * (xx + zz),   2.0 * (yz + wx)),
		vec3(2.0 * (xz + wy),       2.0 * (yz - wx),         1.0 - 2.0 * (xx + yy))
	);
}

vec3 srgb_to_linear(vec3 color) {
	vec3 lower = color / 12.92;
	vec3 higher = pow((color + 0.055) / 1.055, vec3(2.4));
	vec3 cutoff = step(color, vec3(0.04045));
	return mix(higher, lower, cutoff);
}

vec4 fetch_core(int texel) {
	return texelFetch(splat_core, ivec2(texel % core_width, texel / core_width), 0);
}

vec4 fetch_sh(int texel) {
	return texelFetch(splat_sh, ivec2(texel % sh_width, texel / sh_width), 0);
}

vec4 fetch_skin(int texel) {
	return texelFetch(splat_skin, ivec2(texel % skin_width, texel / skin_width), 0);
}

vec3 eval_sh(vec3 dir, float c[48], int deg) {
	vec3 rgb = vec3(0.5) + vec3(c[0], c[1], c[2]) * SH_C0;
	if (deg >= 1) {
		float x = dir.x, y = dir.y, z = dir.z;
		rgb += -vec3(c[3], c[4], c[5]) * SH_C1 * y
			+ vec3(c[6], c[7], c[8]) * SH_C1 * z
			- vec3(c[9], c[10], c[11]) * SH_C1 * x;
		if (deg >= 2) {
			float xx = x * x, yy = y * y, zz = z * z;
			float xy = x * y, yz = y * z, xz = x * z;
			rgb += vec3(c[12], c[13], c[14]) * SH_C2_0 * xy
				- vec3(c[15], c[16], c[17]) * SH_C2_1 * yz
				+ vec3(c[18], c[19], c[20]) * SH_C2_2 * (2.0 * zz - xx - yy)
				- vec3(c[21], c[22], c[23]) * SH_C2_3 * xz
				+ vec3(c[24], c[25], c[26]) * SH_C2_4 * (xx - yy);
			if (deg >= 3) {
				rgb += -vec3(c[27], c[28], c[29]) * SH_C3_0 * y * (3.0 * xx - yy)
					+ vec3(c[30], c[31], c[32]) * SH_C3_1 * xy * z
					- vec3(c[33], c[34], c[35]) * SH_C3_2 * y * (4.0 * zz - xx - yy)
					+ vec3(c[36], c[37], c[38]) * SH_C3_3 * z * (2.0 * zz - 3.0 * xx - 3.0 * yy)
					- vec3(c[39], c[40], c[41]) * SH_C3_4 * x * (4.0 * zz - xx - yy)
					+ vec3(c[42], c[43], c[44]) * SH_C3_5 * z * (xx - yy)
					- vec3(c[45], c[46], c[47]) * SH_C3_6 * x * (xx - 3.0 * yy);
			}
		}
	}
	return max(vec3(0.0), rgb);
}

void vertex() {
	POSITION = vec4(2.0, 2.0, 2.0, 1.0);
	v_color = vec4(0.0);
	v_t = vec2(0.0);

	int local = int(UV.x + 0.5);
	int corner = int(UV.y + 0.5);
	int sorted_pos = INSTANCE_ID * SPLATS_PER_INSTANCE + local;

	if (sorted_pos < point_count) {
		int sidx = sorted_pos;
		if (use_order) {
			sidx = int(texelFetch(order_data, ivec2(sorted_pos % order_width, sorted_pos / order_width), 0).r + 0.5);
		}

		int core_base = sidx * CORE_TEXELS_PER_SPLAT;
		vec4 t0 = fetch_core(core_base + 0);
		vec4 t1 = fetch_core(core_base + 1);
		vec4 t2 = fetch_core(core_base + 2);

		vec3 splat_pos = t0.xyz;
		float opacity = clamp(t2.z, 0.0, 1.0);
		mat3 cov3d = mat3(
			vec3(t1.x, t1.y, t1.z),
			vec3(t1.y, t1.w, t2.x),
			vec3(t1.z, t2.x, t2.y)
		);

		vec4 skin_q = vec4(0.0, 0.0, 0.0, 1.0);
		if (skin_enabled) {
			int skin_base = sidx * SKIN_TEXELS_PER_SPLAT;
			vec4 jf = fetch_skin(skin_base + 0);
			vec4 w = fetch_skin(skin_base + 1);
			int j0 = int(jf.x + 0.5);
			vec4 r0 = texelFetch(bone_dq, ivec2(j0 * 2, 0), 0);
			vec4 real = vec4(0.0);
			vec4 dual = vec4(0.0);
			for (int k = 0; k < 4; k++) {
				float wk = w[k];
				if (wk > 0.0) {
					int jk = int(jf[k] + 0.5);
					vec4 rk = texelFetch(bone_dq, ivec2(jk * 2, 0), 0);
					vec4 dk = texelFetch(bone_dq, ivec2(jk * 2 + 1, 0), 0);
					float s = dot(rk, r0) < 0.0 ? -wk : wk;
					real += s * rk;
					dual += s * dk;
				}
			}
			float rl = length(real);
			if (rl > 1e-6) {
				real /= rl;
				dual /= rl;
				dual -= dot(real, dual) * real;
				vec3 t = 2.0 * qmul(dual, vec4(-real.xyz, real.w)).xyz;
				splat_pos = qrot(real, splat_pos) + t;
				mat3 R = quat_to_mat3(real);
				cov3d = R * cov3d * transpose(R);
				skin_q = real;
			}
		}

		vec4 world_pos = MODEL_MATRIX * vec4(splat_pos, 1.0);
		vec4 view_pos = VIEW_MATRIX * world_pos;
		vec4 clip_pos = PROJECTION_MATRIX * view_pos;

		if (view_pos.z < -0.0001 && clip_pos.w > 0.0) {
			mat3 object_linear = mat3(MODEL_MATRIX[0].xyz, MODEL_MATRIX[1].xyz, MODEL_MATRIX[2].xyz);
			mat3 world_cov = object_linear * cov3d * transpose(object_linear);

			vec2 tan_fov_inv = vec2(PROJECTION_MATRIX[0][0], PROJECTION_MATRIX[1][1]);
			vec2 focal = (VIEWPORT_SIZE - 1.0) * 0.5 * tan_fov_inv;
			vec2 tan_fov = 1.0 / abs(tan_fov_inv);
			float depth_inv = -1.0 / view_pos.z;
			focal *= depth_inv;
			vec2 m = clamp(view_pos.xy * depth_inv, -tan_fov * 1.3, tan_fov * 1.3);
			mat3 view_linear = mat3(VIEW_MATRIX[0].xyz, VIEW_MATRIX[1].xyz, VIEW_MATRIX[2].xyz);
			mat3 jacobian = mat3(
				vec3(focal.x, 0.0, 0.0),
				vec3(0.0, focal.y, 0.0),
				vec3(focal.x * m.x, focal.y * m.y, 0.0)
			);
			mat3 screen_transform = jacobian * view_linear;
			mat3 cov2d_m = screen_transform * world_cov * transpose(screen_transform);
			float det_raw = cov2d_m[0][0] * cov2d_m[1][1] - cov2d_m[0][1] * cov2d_m[0][1];
			vec3 cov2d = vec3(cov2d_m[0][0] + 0.3, cov2d_m[0][1], cov2d_m[1][1] + 0.3);
			float det = cov2d.x * cov2d.z - cov2d.y * cov2d.y;

			if (det > 0.0) {
				float mid = 0.5 * (cov2d.x + cov2d.z);
				float disc = sqrt(max(0.0, mid * mid - det));
				float lambda1 = mid + disc;
				float lambda2 = max(mid - disc, 0.0);

				vec2 e1;
				if (abs(cov2d.y) < 1e-6) {
					e1 = (cov2d.x >= cov2d.z) ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
				} else {
					e1 = normalize(vec2(cov2d.y, lambda1 - cov2d.x));
				}
				vec2 e2 = vec2(-e1.y, e1.x);

				float cutoff = max(alpha_cutoff, 1e-6);
				float ext = min(quad_extent, sqrt(2.0 * log(max(opacity, cutoff) / cutoff)));
				float r1 = ext * sqrt(lambda1);
				float r2 = ext * sqrt(lambda2);

				vec2 corner_sign = vec2(
					(corner == 1 || corner == 2) ? 1.0 : -1.0,
					(corner >= 2) ? 1.0 : -1.0
				);
				vec2 pixel_offset = corner_sign.x * r1 * e1 + corner_sign.y * r2 * e2;
				vec2 ndc_offset = pixel_offset * 2.0 / VIEWPORT_SIZE;

				vec4 pos = clip_pos;
				pos.xy += ndc_offset * clip_pos.w;
				POSITION = pos;
				v_t = corner_sign * ext;

				float c[48];
				int sh_base = sidx * SH_TEXELS_PER_SPLAT;
				for (int j = 0; j < 12; j++) {
					vec4 sh_texel = fetch_sh(sh_base + j);
					c[j * 4 + 0] = sh_texel.x;
					c[j * 4 + 1] = sh_texel.y;
					c[j * 4 + 2] = sh_texel.z;
					c[j * 4 + 3] = sh_texel.w;
				}

				vec3 view_dir = normalize(inverse(object_linear) * (world_pos.xyz - CAMERA_POSITION_WORLD));
				if (skin_enabled) {
					view_dir = qrot(vec4(-skin_q.xyz, skin_q.w), view_dir);
				}

				float eff_opacity = opacity;
				if (aa_compensation) {
					eff_opacity *= sqrt(clamp(det_raw / det, 0.0, 1.0));
				}
				vec3 base_color = eval_sh(view_dir, c, sh_degree);
				v_color = vec4(base_color, eff_opacity);
			}
		}
	}
}

void fragment() {
	float power = -0.5 * dot(v_t, v_t);
	float a = v_color.a * exp(power);
	if (a < alpha_cutoff) {
		discard;
	}
	vec3 albedo = v_color.rgb;
	if (!OUTPUT_IS_SRGB) {
		albedo = srgb_to_linear(albedo);
	}
	ALBEDO = albedo;
	ALPHA = clamp(a, 0.0, 1.0);
}
