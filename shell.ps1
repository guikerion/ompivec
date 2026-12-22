param(
    [Parameter(Position=0)] [string]$Cmd = "",
    [Parameter(ValueFromRemainingArguments=$true)] [string[]]$Rest
)
$root = $PSScriptRoot
$cmp  = Join-Path $root "ompivec.exe"

function Show-Help {
    Write-Host "omv 2.2.1 - ompivec CLI (x86-64 AOT, register-opt, zero-copy shm)"
    Write-Host "  demo                            launch raytraced 3D arena (temp, purged on exit)"
    Write-Host "  status | list | clear | help | exit"
    Write-Host "  run <file.omv|.omc> [--key p]   compile & run .omv, or open .omc"
    Write-Host "  build <file.omv> [flags]        --target exe|linux|omc|c|cpp|rs|js|py|h --cc --encrypt p --explain --asm"
    Write-Host "  pack <file.omv> [--encrypt p]   pack OMCV v2/v3 container"
    Write-Host "  linux <file.omv>                build static Linux x86-64 ELF64"
    Write-Host "  dll <file.omv> [out.dll]        build PE64 DLL (.edata + Win64 ABI)"
    Write-Host "  offsets <file.omv>              export struct offsets (.json + .h)"
    Write-Host "  inspect <file>                  inspect .exe / .elf / .omc headers & ISA"
    Write-Host "  serve [--port N] [--dir P]      start HTTP/1.1 + WebSocket + JSON server"
    Write-Host "  http <METHOD> <URL> [flags]     HTTP/HTTPS API client (--body, --header)"
    Write-Host "  json <file|str> [--get path]    validate/query JSON (RFC 8259)"
    Write-Host "  ws-ping <ws://url> [msg]        test WebSocket handshake & echo"
    Write-Host "  emulate <file.omv>              execute in sandboxed VM runner"
    Write-Host "  to-audio <file> [out.wav]       encode file to 44.1kHz FSK audio"
    Write-Host "  from-audio <in.wav> [out]       decode OMVA audio back to file"
    Write-Host "  new <name> | fix <file.omv> | addon ... | native ..."
    Write-Host "  ps <cmd>                        execute PowerShell command"
    Write-Host "  (or type .omv statements directly, e.g.: audio_tone(440, 200, 0); emit `"hi`";)"
}

function Run-TempDemo {
    if (-not (Test-Path $cmp)) { Write-Host "compiler not found: $cmp"; return }
    $fnt = Join-Path $root "assets\fonts\smooth.bin"
    $tmp = Join-Path $env:TEMP ("omv_demo_" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path (Join-Path $tmp "assets\fonts") | Out-Null
    if (Test-Path $fnt) { Copy-Item $fnt (Join-Path $tmp "assets\fonts\smooth.bin") -Force }
    $glsl = @"
#version 120
uniform float u_time;
uniform vec2 u_res;
uniform vec2 u_mouse;
uniform vec4 u_params;
vec3 sky(vec3 rd) {
    float h = clamp(rd.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 c = mix(vec3(0.05, 0.07, 0.12), vec3(0.10, 0.22, 0.42), pow(h, 0.65));
    float sun = pow(max(dot(rd, normalize(vec3(0.4, 0.35, -1.0))), 0.0), 32.0);
    return c + vec3(0.6, 0.85, 1.0) * sun * 0.55;
}
float hitSph(vec3 ro, vec3 rd, vec3 p, float r) {
    vec3 oc = ro - p; float b = dot(oc, rd); float h = b * b - (dot(oc, oc) - r * r);
    if (h < 0.0) return -1.0; float t = -b - sqrt(h); return t > 0.05 ? t : -1.0;
}
vec3 shade(vec3 ro, vec3 rd, vec3 tgt, float fl) {
    float tf = rd.y < -0.001 ? (-ro.y / rd.y) : 1e9;
    vec3 sL = vec3(-2.8, 0.9, -3.2); vec3 sR = vec3(2.8, 0.9, -3.2);
    float tT = hitSph(ro, rd, tgt, 0.55); if (tT < 0.0) tT = 1e9;
    float tL = hitSph(ro, rd, sL, 0.9);   if (tL < 0.0) tL = 1e9;
    float tR = hitSph(ro, rd, sR, 0.9);   if (tR < 0.0) tR = 1e9;
    float t = min(min(tf, tT), min(tL, tR));
    if (t > 40.0) return sky(rd);
    vec3 p = ro + rd * t; vec3 n = vec3(0.0, 1.0, 0.0); vec3 ld = normalize(vec3(0.6, 1.0, 0.5));
    if (t == tT) {
        n = normalize(p - tgt);
        float rim = pow(1.0 - max(dot(n, -rd), 0.0), 2.5);
        float pulse = 0.8 + 0.2 * sin(u_time * 8.0);
        return vec3(1.0, 0.28, 0.12) * pulse + vec3(1.0, 0.9, 0.5) * pow(max(dot(reflect(rd, n), ld), 0.0), 24.0) + vec3(1.0, 0.5, 0.2) * rim + vec3(0.9, 0.95, 1.0) * fl * 0.4;
    }
    if (t == tL || t == tR) {
        vec3 ctr = (t == tL) ? sL : sR; n = normalize(p - ctr);
        vec3 ref = reflect(rd, n); float fr = 0.15 + 0.85 * pow(1.0 - max(dot(n, -rd), 0.0), 4.0);
        vec3 env = sky(ref); if (hitSph(p + n * 0.01, ref, tgt, 0.55) > 0.0) env = vec3(1.0, 0.35, 0.15) * 1.4;
        return mix(vec3(0.08, 0.12, 0.18), env, fr) + vec3(1.0) * pow(max(dot(ref, ld), 0.0), 48.0);
    }
    float g = mod(floor(p.x) + floor(p.z), 2.0);
    vec3 base = mix(vec3(0.06, 0.08, 0.11), vec3(0.11, 0.14, 0.19), g);
    float dT = length(p - tgt); float glow = 1.6 / (1.0 + dT * dT * 0.65);
    float sh = min(hitSph(p + vec3(0.0, 0.02, 0.0), ld, sL, 0.9) > 0.0 ? 0.3 : 1.0, hitSph(p + vec3(0.0, 0.02, 0.0), ld, sR, 0.9) > 0.0 ? 0.3 : 1.0);
    vec3 ref = reflect(rd, n); vec3 env = sky(ref);
    if (hitSph(p + n * 0.01, ref, tgt, 0.55) > 0.0) env = vec3(1.0, 0.32, 0.15) * 1.2;
    vec3 col = base * sh + vec3(1.0, 0.35, 0.12) * glow * 0.45 + env * 0.25;
    float fog = clamp(t / 28.0, 0.0, 1.0);
    return mix(col, sky(rd), fog * fog);
}
void main() {
    vec2 uv = (gl_FragCoord.xy * 2.0 - u_res) / u_res.y;
    vec3 ro = vec3(0.0, 1.35 + sin(u_time * 1.5) * 0.04, 3.8);
    vec3 rd = normalize(vec3(uv.x, uv.y - 0.12, -1.65));
    vec3 tgt = vec3(u_params.x * 2.2, 1.25 + u_params.y * 1.2, -0.5);
    float fl = u_params.z; vec3 col = shade(ro, rd, tgt, fl);
    if (fl > 0.05) {
        vec2 m = vec2(u_mouse.x, u_res.y - u_mouse.y); vec2 muv = (m * 2.0 - u_res) / u_res.y;
        float beam = exp(-abs(uv.x - muv.x * (uv.y + 1.0)) * 45.0) * step(uv.y, muv.y + 0.05);
        col += vec3(0.3, 0.85, 1.0) * (beam * fl * 1.2 + exp(-length(uv - muv) * 12.0) * fl);
    }
    col = col / (col + vec3(1.0));
    gl_FragColor = vec4(pow(col, vec3(0.4545)), 1.0);
}
"@
    $omv = @"
window(800, 480, "ompivec 3D Arena");
gpu_init();
gpu_vsync(0);
gpu_shader("game.glsl");
gpu_param("scale", 1.0);
audio_init();
i64 run = 1; i64 k = 0; i64 mx = 0; i64 my = 0; i64 md = 0; i64 prev_md = 0;
i64 score = 0; i64 shots = 0; i64 hits = 0; i64 r = 0; i64 fire = 0; i64 hit_ok = 0;
f64 tx = 0.0; f64 ty = 0.0; f64 fl = 0.0; f64 fx = 0.0; f64 fy = 0.0;
f64 sx = 0.0; f64 sy = 0.0; f64 pxf = 0.0; f64 pyf = 0.0; f64 ddx = 0.0; f64 ddy = 0.0;
i64 cx1 = 0; i64 cy1 = 0;
while run == 1 {
    mx = mouse_x(); my = mouse_y(); md = mouse_down();
    fire = 0;
    if md == 1 { if prev_md == 0 { fire = 1; } }
    prev_md = md;
    k = key("SPACE"); if k == 1 { fire = 1; }
    if fl > 0.0 { fl = fl - 0.14; if fl < 0.0 { fl = 0.0; } }
    if fire == 1 {
        shots = shots + 1; fl = 1.0; hit_ok = 0;
        fx = tx * 2.2; fy = ty * 1.2; fy = fy - 0.10;
        sx = fx * 1.65; sx = sx / 4.30;
        sy = fy * 1.65; sy = sy / 4.30; sy = sy + 0.12;
        pxf = sx * 240.0; pxf = pxf + 400.0;
        pyf = sy * 240.0; pyf = 240.0 - pyf;
        ddx = mx - pxf; ddx = abs(ddx);
        ddy = my - pyf; ddy = abs(ddy);
        if ddx < 52.0 {
            if ddy < 52.0 {
                hit_ok = 1; hits = hits + 1; score = score + 100;
                audio_tone(880.0, 80, 0);
                r = rand(); r = r % 200; fx = r; fx = fx - 100.0; tx = fx / 100.0;
                r = rand(); r = r % 80;  fy = r; fy = fy - 40.0;  ty = fy / 100.0;
            }
        }
        if hit_ok == 0 { audio_tone(220.0, 65, 1); }
        sleep(90);
    }
    gpu_param("bounces", tx); gpu_param("fov", ty); gpu_param("speed", fl);
    gpu_clear(0x0B0E14); omvtrace_draw();
    cx1 = mx - 10; gpu_rect(cx1, my, 21, 2, 0x3FB950);
    cy1 = my - 10; gpu_rect(mx, cy1, 2, 21, 0x3FB950);
    gpu_rect(0, 0, 800, 34, 0x0D1117); gpu_rect(0, 34, 800, 1, 0x222A36);
    gpu_text(14, 10, 2, 0xE6EDF3, "ompivec 3D Arena");
    gpu_text(250, 10, 2, 0x8B949E, "Score:"); gpu_num(322, 10, 2, 0x3FB950, score);
    gpu_text(420, 10, 2, 0x8B949E, "Hits:");  gpu_num(478, 10, 2, 0xD29922, hits);
    gpu_text(530, 10, 2, 0x8B949E, "Shots:"); gpu_num(602, 10, 2, 0xE6EDF3, shots);
    gpu_text(672, 10, 2, 0x6E7681, "FPS"); fps_hud(716, 10, 2, 0x58A6FF);
    gpu_text(14, 452, 2, 0x8B949E, "Click or Space: Shoot orange target sphere   ESC: Exit");
    gpu_present();
    if win_open == 0 { run = 0; }
    k = key("ESC"); if k == 1 { run = 0; }
}
audio_close();
"@
    Set-Content -Encoding ASCII (Join-Path $tmp "game.glsl") $glsl
    Set-Content -Encoding UTF8  (Join-Path $tmp "game.omv")  $omv
    Push-Location $tmp
    try {
        & $cmp game.omv game.exe
        if ($LASTEXITCODE -eq 0) { Start-Process (Join-Path $tmp "game.exe") -WorkingDirectory $tmp -Wait }
    } finally {
        Pop-Location
        Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "demo closed and purged (nothing saved on disk)." -ForegroundColor Green
    }
}

function Run-InlineOmv([string]$code) {
    $tmp = Join-Path $env:TEMP ("omv_eval_" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    $src = Join-Path $tmp "eval.omv"; $exe = Join-Path $tmp "eval.exe"
    Set-Content -Encoding UTF8 $src $code
    try {
        & $cmp $src $exe --console
        if ($LASTEXITCODE -eq 0) { & $exe }
    } finally {
        Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Invoke-Omv([string]$c0, [string[]]$a, [string]$rawLine) {
    $cl = $c0.ToLowerInvariant()
    switch ($cl) {
        "help"       { Show-Help }
        "demo"       { Run-TempDemo }
        "ps"         { if ($rawLine.Length -gt 3) { Invoke-Expression $rawLine.Substring(3) } }
        "status"     {
            Write-Host "workspace: $root"
            Write-Host ("  compiler: " + $(if (Test-Path $cmp) { "OK" } else { "MISSING" }))
            Write-Host ("  font:     " + $(if (Test-Path (Join-Path $root "assets\fonts\smooth.bin")) { "smooth.bin OK" } else { "MISSING" }))
            Write-Host ("  linux:    " + $(if (Test-Path (Join-Path $root "linux\omv_linux_runner.c")) { "omv_linux_runner.c OK" } else { "MISSING" }))
            & $cmp --addon list
            & $cmp --native-list
        }
        "list"       {
            Get-ChildItem $root -File | Where-Object { $_.Extension -in '.omv','.omc','.elf','.exe','.py','.c','.cpp','.h','.rs','.js','.wav' } |
                Sort-Object Extension,Name | ForEach-Object { Write-Host ("  {0,-8} {1,9} B  {2}" -f $_.Extension, $_.Length, $_.Name) }
        }
        "run"        {
            if ($a.Count -lt 1) { Write-Host "usage: run <file.omv|.omc> [--key pass]"; return }
            $f = $a[0]; $extra = if ($a.Count -gt 1) { $a[1..($a.Count-1)] } else { @() }
            if ($f.ToLowerInvariant().EndsWith(".omc")) {
                $full = (Resolve-Path $f).Path
                if ($extra.Count -gt 0) { & $cmp --run-omc $full @extra }
                elseif (Test-Path (Join-Path $root "omc_open.exe")) { Start-Process (Join-Path $root "omc_open.exe") -ArgumentList "`"$full`"" }
                else { & $cmp --run-omc $full }
            } else {
                $out = [IO.Path]::ChangeExtension($f, ".exe")
                & $cmp $f $out @extra
                if ($LASTEXITCODE -eq 0) { & $out }
            }
        }
        "build"      { if ($a.Count -ge 1) { & $cmp @a } else { Write-Host "usage: build <file.omv> [flags]" } }
        "pack"       { if ($a.Count -ge 1) { & $cmp $a[0] --target omc @($a | Select-Object -Skip 1) } }
        "linux"      { if ($a.Count -ge 1) { & $cmp $a[0] --target linux @($a | Select-Object -Skip 1) } }
        "dll"        { if ($a.Count -ge 1) { & $cmp $a[0] --target dll @($a | Select-Object -Skip 1) } }
        "offsets"    { if ($a.Count -ge 1) { & $cmp $a[0] --emit-offsets } }
        "inspect"    { if ($a.Count -ge 1) { & $cmp --inspect $a[0] } }
        "serve"      { & $cmp --serve @a }
        "http"       { & $cmp --http @a }
        "json"       { & $cmp --json @a }
        "ws-ping"    { & $cmp --ws-ping @a }
        "emulate"    { if ($a.Count -ge 1) { & $cmp --emulate $a[0] } }
        "to-audio"   { if ($a.Count -ge 1) { & $cmp --to-audio @a } }
        "from-audio" { if ($a.Count -ge 1) { & $cmp --from-audio @a } }
        "fix"        { if ($a.Count -ge 1) { & $cmp $a[0] --fix } }
        "addon"      { & $cmp --addon @a }
        "native"     {
            $act = if ($a.Count -ge 1) { $a[0].ToLowerInvariant() } else { "list" }
            if ($act -eq "set" -and $a.Count -ge 3) { & $cmp --native-set $a[1] $a[2] }
            elseif ($act -eq "restore") { if ($a.Count -ge 2) { & $cmp --native-restore $a[1] } else { & $cmp --native-restore } }
            else { & $cmp --native-list }
        }
        "new"        {
            if ($a.Count -lt 1) { Write-Host "usage: new <name>"; return }
            $fn = if ($a[0].EndsWith(".omv")) { $a[0] } else { "$($a[0]).omv" }
            "window(640,360,`"$($a[0])`");`r`ngpu_init();`r`ngpu_vsync(0);`r`ni64 run=1;i64 k=0;`r`nwhile run==1{`r`n  gpu_clear(0x0B0E14);`r`n  gpu_text(24,24,2,0xE6EDF3,`"Hello from $($a[0])`");`r`n  fps_hud(580,20,2,0x58A6FF);`r`n  gpu_present();`r`n  if win_open==0{run=0;}k=key(`"ESC`");if k==1{run=0;}`r`n}`r`n" |
                Set-Content -Encoding UTF8 $fn
            Write-Host "created $fn"
        }
        default {
            if ($rawLine -match '^\s*(emit |print |rmsnorm_|softmax_|silu_|gemm_|i64 |f64 |v3 |arena_|disk_|ram_|mega_|audio_|http_|window\(|gpu_|c_event\(|mem_|simd_|nn_|repeat |bench |watch\(|assert\(|shm_open\(|struct |const |#\[|asm|export |ws_|tcp_|env_|file_|fn |[A-Za-z_][A-Za-z0-9_]*\s*=|xor_crypt\()') {
                Run-InlineOmv $rawLine
            } else {
                Write-Host "unknown command '$c0' (type 'help' or 'demo')"
            }
        }
    }
}

if ($Cmd -eq "") {
    Write-Host "ompivec 2.2.1 interactive shell (type 'help', 'demo' or 'exit')"
    while ($true) {
        $line = Read-Host "omv"
        if ($null -eq $line) { break }
        $line = $line.Trim()
        if ($line -eq "") { continue }
        if ($line -in @("exit","quit","q")) { break }
        if ($line -in @("cls","clear")) { Clear-Host; continue }
        $toks = @([regex]::Matches($line, '"([^"]*)"|(\S+)') | ForEach-Object { if ($_.Groups[1].Success) { $_.Groups[1].Value } else { $_.Groups[2].Value } })
        if ($toks.Count -gt 0) {
            $ra = if ($toks.Count -gt 1) { @($toks[1..($toks.Count-1)]) } else { @() }
            Invoke-Omv $toks[0] $ra $line
        }
    }
} else {
    Invoke-Omv $Cmd $Rest ($Cmd + " " + ($Rest -join " "))
}
