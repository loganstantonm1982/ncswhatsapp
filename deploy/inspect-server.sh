#!/usr/bin/env bash
# Read-only inventory. Never prints environment variables or credentials.
set -u
section() { printf '\n%s\n' "$1"; }
section 'Operating system'
if [ -r /etc/os-release ]; then cat /etc/os-release; fi
uname -m
section 'CPU'
if command -v lscpu >/dev/null; then lscpu; fi
section 'Memory'
if command -v free >/dev/null; then free -h; fi
section 'Storage'
df -hT /
section 'Listening TCP ports (read-only)'
if command -v ss >/dev/null; then ss -lnt; fi
section 'Docker/Compose availability'
if command -v docker >/dev/null; then
    docker --version
    docker compose version
    docker version --format 'Server: {{.Server.Version}}'
else
    printf '%s\n' 'Docker CLI not installed'
fi
section '.NET availability'
if command -v dotnet >/dev/null; then dotnet --list-sdks; dotnet --list-runtimes; else printf '%s\n' '.NET CLI not installed on host (container compatibility still needs testing)'; fi
