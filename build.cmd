@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "FX=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "CSC=%FX%\csc.exe"
if not exist "%CSC%" (
  echo Windows x64 with .NET Framework 4.8 is required.
  goto fail
)
if not exist bin mkdir bin
if not exist bin goto fail
set "LIB=%FX%;%FX%\WPF"
"%CSC%" /target:winexe /out:bin\WeChatGifExporter.exe @build.rsp
if errorlevel 1 goto fail
echo Built bin\WeChatGifExporter.exe
if /i "%~1"=="-Test" (
  "%CSC%" /target:exe /main:GifKeeper.OfflineTests /out:bin\OfflineTests.exe @build.rsp tests\OfflineTests.cs
  if errorlevel 1 goto fail
  bin\OfflineTests.exe
  if errorlevel 1 goto fail
)
popd
exit /b 0
:fail
popd
exit /b 1
