@echo off
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo Error: .NET Framework 4.0 csc.exe not found at %CSC%
    exit /b 1
)
"%CSC%" /nologo /optimize+ /platform:x64 /win32icon:assets\ompivec.ico /out:ompivec.exe bootstrap\ompivec.cs bootstrap\ompivec_net.cs bootstrap\ompivec_v2.cs bootstrap\ompivec_v3.cs bootstrap\ompivec_ai.cs bootstrap\ompivec_sys.cs bootstrap\ompivec_elf.cs || exit /b 1
"%CSC%" /nologo /optimize+ /platform:x64 /win32icon:assets\omc.ico /out:omc_open.exe assets\omc_open.cs || exit /b 1
ompivec.exe "omv_suite (Source).omv" "omv_suite (Windows).exe" || exit /b 1
ompivec.exe "omv_suite (Source).omv" "omv_suite (Win+Linux).omc" --target omc || exit /b 1
echo Build complete!