#!/bin/bash
# Stops the desktop app so its output directory can be rebuilt.
# A running WinUI app holds SupOCR.Application.dll and SupOCR.Domain.dll open, and MSBuild
# reports that as a copy failure rather than as "the app is running", which is easy to
# misread as a code error. PowerShell is used because MSYS mangles the /F switch of taskkill.
powershell -NoProfile -Command "Get-Process SupOCR.App -ErrorAction SilentlyContinue | Stop-Process -Force" 2>/dev/null

for i in 1 2 3 4 5; do
  if ! powershell -NoProfile -Command "if (Get-Process SupOCR.App -ErrorAction SilentlyContinue) { exit 1 }" 2>/dev/null; then
    sleep 1
  else
    exit 0
  fi
done
echo "could not stop SupOCR.App.exe" >&2
exit 1
