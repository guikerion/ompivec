ompivec 0.8 fps hud (open-source design)
- built-in variable: fps (i64), updated every 250ms via GetTickCount64:
    fps = (frames * 1000) / elapsed_ms
- overlay call: fps_hud(x, y, scale, 0xRRGGBB)
    uses a 3x5 bitmap font packed into 50 bytes in .rdata and queues all
    rectangles into the same single-draw-call OpenGL vertex batch.
- file export: fps_save("fps_log.txt")
    writes "fps: <value>\r\n" to disk using kernel32 CreateFileA + WriteFile.
- full implementation: bootstrap\ompivec.cs (EmitFpsHud / BuildFont3x5)
