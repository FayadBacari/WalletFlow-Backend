#!/usr/bin/env bash
# Crée une base jetable sur le PostgreSQL local, la migre avec l'outil de production, y mesure les requêtes
# chaudes sur un million de paiements, puis la supprime. Usage : database/perf/mesurer.sh [fichier-de-sortie]
set -euo pipefail
racine="$(cd "$(dirname "$0")/../.." && pwd)"
base="walletflow_perf_$(date +%s)"
sortie="${1:-/dev/stdout}"
trap 'psql -d postgres -qc "DROP DATABASE IF EXISTS \"$base\" WITH (FORCE)" >/dev/null' EXIT

psql -d postgres -qc "CREATE DATABASE \"$base\""
WALLETFLOW_MIGRATIONS_CONNEXION="Host=localhost;Database=$base;Username=$(whoami)" \
  dotnet run --project "$racine/src/Host/WalletFlow.Database" -- appliquer >/dev/null
psql -d "$base" -X -q -f "$racine/database/perf/un-million-de-paiements.sql" >"$sortie"
