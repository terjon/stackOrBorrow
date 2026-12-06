#!/usr/bin/env bash
#
# File: setup-dev.sh
# Purpose: Validates and installs development prerequisites for Stack Or Borrow (Stellar Mantis: Cosmic Edition)
#          on macOS and Linux, then restores both .NET 10 solutions.
# Structure:
#   - CLI flag parsing (--check-only, --skip-restore, --help)
#   - Prerequisite checks & idempotent installers (.NET 10 SDK, Node.js 22+, ElectronNET.CLI)
#   - Solution NuGet restore verification (server & client solutions)
#

set -euo pipefail

CHECK_ONLY=false
SKIP_RESTORE=false
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"

# Ensure user-local dotnet and nvm paths are visible if already installed
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$HOME/.local/bin:$PATH"
if [[ -s "${NVM_DIR:-$HOME/.nvm}/nvm.sh" ]]; then
    # shellcheck disable=SC1091
    source "${NVM_DIR:-$HOME/.nvm}/nvm.sh"
fi

usage() {
    cat <<EOF
Usage: ./scripts/setup-dev.sh [options]

Options:
  --check-only     Validate prerequisites without installing anything.
  --skip-restore   Skip 'dotnet restore' for the server and client solutions.
  -h, --help       Show this help message.
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --check-only)   CHECK_ONLY=true; shift ;;
        --skip-restore) SKIP_RESTORE=true; shift ;;
        -h|--help)      usage; exit 0 ;;
        *)              echo "Unknown option: $1" >&2; usage; exit 1 ;;
    esac
done

OS_NAME="$(uname -s)"
MISSING=0

info()  { printf "\033[1;36m[INFO]\033[0m  %s\n" "$1"; }
ok()    { printf "\033[1;32m[OK]\033[0m    %s\n" "$1"; }
warn()  { printf "\033[1;33m[WARN]\033[0m  %s\n" "$1"; }
err()   { printf "\033[1;31m[ERROR]\033[0m %s\n" "$1" >&2; }

has_dotnet_10() {
    command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -qE '^10\.'
}

install_dotnet_10() {
    info "Installing .NET 10 SDK into ${DOTNET_ROOT}..."
    local installer="/tmp/dotnet-install.sh"
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$installer"
    chmod +x "$installer"
    "$installer" --channel 10.0 --install-dir "$DOTNET_ROOT"
    rm -f "$installer"
    export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"
    warn "Add the following to your shell profile (~/.bashrc or ~/.zshrc) if not already present:"
    echo '  export DOTNET_ROOT="$HOME/.dotnet"'
    echo '  export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"'
}

has_node_22() {
    if ! command -v node >/dev/null 2>&1; then
        return 1
    fi
    local major
    major="$(node -v | sed -E 's/^v([0-9]+).*/\1/')"
    [[ "$major" -ge 22 ]]
}

install_node_22() {
    if [[ "$OS_NAME" == "Darwin" ]] && command -v brew >/dev/null 2>&1; then
        info "Installing Node.js 22 via Homebrew..."
        brew install node@22
        brew link --overwrite --force node@22 || true
        return
    fi

    info "Installing Node.js 22 via nvm (user-local, works on macOS and all Linux distros)..."
    export NVM_DIR="${NVM_DIR:-$HOME/.nvm}"
    if [[ ! -s "$NVM_DIR/nvm.sh" ]]; then
        curl -fsSL https://raw.githubusercontent.com/nvm-sh/nvm/v0.40.1/install.sh | bash
    fi
    # shellcheck disable=SC1091
    source "$NVM_DIR/nvm.sh"
    nvm install 22
    nvm use 22
    nvm alias default 22
}

has_electron_cli() {
    command -v electronize >/dev/null 2>&1 \
        || (command -v dotnet >/dev/null 2>&1 && dotnet tool list -g 2>/dev/null | grep -iq 'electronnet\.cli')
}

install_electron_cli() {
    info "Installing ElectronNET.CLI global dotnet tool..."
    dotnet tool install --global ElectronNET.CLI || dotnet tool update --global ElectronNET.CLI
}

info "Stack Or Borrow — Dev Environment Setup (${OS_NAME})"

# 1. Git
if command -v git >/dev/null 2>&1; then
    ok "Git $(git --version | awk '{print $3}')"
else
    warn "Git is not installed. Please install Git via your system package manager."
    MISSING=$((MISSING + 1))
fi

# 2. .NET 10 SDK
if has_dotnet_10; then
    DOTNET_VER="$(dotnet --list-sdks | grep -E '^10\.' | tail -n 1 | awk '{print $1}')"
    ok ".NET 10 SDK (${DOTNET_VER})"
else
    if [[ "$CHECK_ONLY" == true ]]; then
        err ".NET 10 SDK is missing."
        MISSING=$((MISSING + 1))
    else
        install_dotnet_10
        ok ".NET 10 SDK installed ($(dotnet --version))"
    fi
fi

# 3. Node.js 22+
if has_node_22; then
    ok "Node.js $(node -v) (npm $(npm -v 2>/dev/null || echo 'unknown'))"
else
    if [[ "$CHECK_ONLY" == true ]]; then
        err "Node.js 22+ is missing (found: $(node -v 2>/dev/null || echo 'none'))."
        MISSING=$((MISSING + 1))
    else
        install_node_22
        ok "Node.js $(node -v) installed"
    fi
fi

# 4. ElectronNET.CLI (for Electron desktop packaging)
if has_electron_cli; then
    ok "ElectronNET.CLI global tool"
else
    if [[ "$CHECK_ONLY" == true ]]; then
        warn "ElectronNET.CLI global tool is not installed (needed for Electron desktop builds)."
        MISSING=$((MISSING + 1))
    else
        install_electron_cli
        ok "ElectronNET.CLI installed"
    fi
fi

if [[ "$CHECK_ONLY" == true ]]; then
    if [[ "$MISSING" -gt 0 ]]; then
        err "Prerequisite check found ${MISSING} missing item(s). Run './scripts/setup-dev.sh' to install."
        exit 1
    fi
    ok "All prerequisites are installed!"
    exit 0
fi

# 5. Restore solutions
if [[ "$SKIP_RESTORE" == false ]]; then
    info "Restoring Server and Client solutions..."
    dotnet restore "${REPO_ROOT}/server/StackOrBorrow.Server.sln"
    dotnet restore "${REPO_ROOT}/client/StackOrBorrow.Client.sln"
    ok "Both solutions restored successfully!"
fi

ok "Dev environment is ready! Run 'dotnet test server/StackOrBorrow.Server.sln' and 'dotnet test client/StackOrBorrow.Client.sln' to verify."
