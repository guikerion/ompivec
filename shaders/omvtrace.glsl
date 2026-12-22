#version 120
// omvtrace 1.1 GPU shader (auto-reloads live when you save this file!)
uniform float u_time;
uniform vec2 u_res;
uniform vec2 u_mouse;
uniform vec4 u_params; // x=bounces, y=fov (zoom), z=speed, w=scale

struct Hit { float t; vec3 n; vec3 col; float refl; };

Hit intersectScene(vec3 ro, vec3 rd, float tt) {
    Hit h; h.t = 1e9; h.n = vec3(0.0, 1.0, 0.0); h.col = vec3(0.0); h.refl = 0.0;
    vec3 cs[3];
    cs[0] = vec3(sin(tt * 0.9) * 1.15, 0.55 + abs(sin(tt * 1.5)) * 0.22, 0.95);
    cs[1] = vec3(-1.35, 0.75, -1.25);
    cs[2] = vec3(1.40, 0.65, -1.05);
    float r2[3]; r2[0] = 0.3025; r2[1] = 0.5625; r2[2] = 0.4225;
    float invR[3]; invR[0] = 1.81818; invR[1] = 1.33333; invR[2] = 1.53846;
    vec3 col[3]; col[0] = vec3(0.31,0.76,0.97); col[1] = vec3(1.0,0.44,0.26); col[2] = vec3(0.88,0.92,0.98);
    float rf[3]; rf[0] = 0.55; rf[1] = 0.35; rf[2] = 0.85;

    for (int i = 0; i < 3; i++) {
        vec3 oc = ro - cs[i];
        float b = dot(oc, rd);
        float c = dot(oc, oc) - r2[i];
        float disc = b * b - c;
        if (disc > 0.0) {
            float t = -b - sqrt(disc);
            if (t > 0.001 && t < h.t) {
                h.t = t; h.n = (ro + rd * t - cs[i]) * invR[i];
                h.col = col[i]; h.refl = rf[i];
            }
        }
    }
    if (rd.y < -0.0001) {
        float tf = -ro.y / rd.y;
        if (tf > 0.001 && tf < h.t) {
            h.t = tf; h.n = vec3(0.0, 1.0, 0.0);
            vec3 p = ro + rd * tf;
            float chk = mod(floor(p.x) + floor(p.z), 2.0);
            h.col = mix(vec3(0.08, 0.11, 0.16), vec3(0.20, 0.27, 0.36), chk);
            h.refl = 0.30;
        }
    }
    return h;
}

vec3 sky(vec3 rd, vec3 ld) {
    float t = clamp(rd.y * 0.5 + 0.5, 0.0, 1.0);
    float sd = max(dot(rd, ld), 0.0); float s2 = sd * sd; float s4 = s2 * s2; float s16 = s4 * s4 * s4 * s4; float s = s16 * s16 * s16;
    return mix(vec3(0.06,0.08,0.13), vec3(0.18,0.36,0.60), t) + vec3(1.0,0.88,0.72) * s;
}

void main() {
    float maxB = (u_params.x > 0.5) ? u_params.x : 3.0;
    float fov  = (u_params.y > 0.1) ? u_params.y : 1.45;
    float spd  = (u_params.z > 0.0) ? u_params.z : 1.0;
    float tt   = u_time * spd;

    vec2 uv = (gl_FragCoord.xy - 0.5 * u_res) / u_res.y;
    vec2 m = clamp((u_mouse / max(u_res, vec2(1.0))) - 0.5, vec2(-0.5), vec2(0.5));
    float yaw = m.x * 2.5 + tt * 0.25;
    vec3 ro = vec3(sin(yaw) * 4.2, max(0.30, 1.55 - m.y * 1.1), cos(yaw) * 4.2);
    vec3 fwd = normalize(vec3(0.0, 0.55, -0.4) - ro);
    vec3 right = normalize(cross(fwd, vec3(0.0, 1.0, 0.0)));
    vec3 up = cross(right, fwd);
    vec3 rd = normalize(fwd * fov + uv.x * right + uv.y * up);
    vec3 ld = normalize(vec3(0.65, 0.85, 0.5));

    vec3 color = vec3(0.0); float energy = 1.0;
    for (int bounce = 0; bounce < 5; bounce++) {
        if (float(bounce) >= maxB) break;
        Hit h = intersectScene(ro, rd, tt);
        if (h.t > 1e8) { color += energy * sky(rd, ld); break; }
        vec3 p = ro + rd * h.t + h.n * 0.002;
        Hit sh = intersectScene(p, ld, tt);
        float shadow = (sh.t < 1e8) ? 0.25 : 1.0;
        float diff = max(dot(h.n, ld), 0.0) * shadow;
        float sp = max(dot(reflect(-ld, h.n), -rd), 0.0); sp *= sp; sp *= sp; sp *= sp; sp *= sp; sp *= sp; float spec = sp * shadow;
        vec3 lc = h.col * (0.20 + 0.80 * diff) + vec3(1.0) * spec * 0.5;
        color += energy * (1.0 - h.refl) * mix(sky(rd, ld), lc, exp(-0.045 * h.t));
        energy *= h.refl; ro = p; rd = reflect(rd, h.n);
        if (energy < 0.02) break;
    }
    gl_FragColor = vec4(pow(clamp(color, 0.0001, 1.0), vec3(0.4545)), 1.0);
}

