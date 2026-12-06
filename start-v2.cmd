@echo off
rem Start DP.LabelInspection V2 WPF workbench (standalone rewrite, see v2\README.md)
cd /d "%~dp0v2"
dotnet run --project src\DP.LabelInspection.V2.Wpf -c Release %*
