@echo off
echo === Running ompivec v3.0.0 test suite ===
ompivec.exe --version || exit /b 1
ompivec.exe tests\test_v3_core.omv _test_core.exe --console || exit /b 1
_test_core.exe || exit /b 1
del _test_core.exe
ompivec.exe tests\test_v3_ai.omv _test_ai.exe --console || exit /b 1
_test_ai.exe || exit /b 1
del _test_ai.exe
ompivec.exe tests\test_v3_sys.omv _test_sys.exe --console || exit /b 1
_test_sys.exe || exit /b 1
del _test_sys.exe
if exist _t_v3.omt del _t_v3.omt
ompivec.exe tests\test_v3_elf.omv _test_v3.elf --target linux || exit /b 1
ompivec.exe tests\test_v3_elf.omv _test_fs.elf --target linux --freestanding || exit /b 1
del _test_v3.elf _test_fs.elf
ompivec.exe examples\high_level_v3.omv _test_hl.exe --console || exit /b 1
_test_hl.exe || exit /b 1
del _test_hl.exe
ompivec.exe examples\memory_toolkit.omv _test_mt.exe --console || exit /b 1
_test_mt.exe || exit /b 1
del _test_mt.exe
ompivec.exe examples\plugin_dll.omv _test_pl.dll --target dll || exit /b 1
del _test_pl.dll
echo === ALL V3.0.0 TESTS PASSED! ===