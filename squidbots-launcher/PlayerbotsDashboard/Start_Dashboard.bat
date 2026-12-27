@echo off
rem SquidBots dashboard: http://localhost:8088 while the server runs.
rem Close this window to stop the dashboard (the game server keeps running).
rem The map shows the zones at once; "Extract maps" above it adds the game's own maps from your client.
cd /d "%~dp0"
start "" http://localhost:8088
"%~dp0..\..\..\Runtime\python\python.exe" -B squidbots.py
pause
