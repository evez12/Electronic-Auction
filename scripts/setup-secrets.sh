#!/usr/bin/env bash
# Stores the API secrets in the .NET user-secrets store (outside the repository).
# Usage: ./scripts/setup-secrets.sh [admin-password]
set -euo pipefail
project="$(dirname "$0")/../src/AuctionApi"
admin_password="${1:-Adm$(shuf -i 100000-999999 -n 1)xY}"

dotnet user-secrets set "Jwt:Key" "$(openssl rand -base64 48)" --project "$project"
dotnet user-secrets set "Integrity:Key" "$(openssl rand -base64 48)" --project "$project"
dotnet user-secrets set "Seed:AdminUsername" "admin" --project "$project"
dotnet user-secrets set "Seed:AdminPassword" "$admin_password" --project "$project"

echo
echo "Secrets saved. Administrator login: admin / $admin_password"
