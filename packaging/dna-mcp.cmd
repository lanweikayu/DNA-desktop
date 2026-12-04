@echo off
"%~dp0python\python.exe" -B -s -X utf8 -u "%~dp0mcp\dna_mcp_server.py" %*
exit /b %ERRORLEVEL%
