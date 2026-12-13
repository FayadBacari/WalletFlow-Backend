#!/usr/bin/env bash
# Prépare la base de développement locale (PostgreSQL 18 sur localhost, authentification « trust »).
# - crée la base walletflow_dev si elle n'existe pas ;
# - applique les migrations avec l'outil WalletFlow.Database ;
# - autorise la connexion des rôles walletflow_api et walletflow_systeme, sans mot de passe : réservé au poste
#   de développement. En production, les mots de passe sont posés au déploiement (§5 de la stratégie de sécurité).
set -euo pipefail
cd "$(dirname "$0")/../.."
BASE="${1:-walletflow_dev}"
SUPER="${PGUSER:-$(whoami)}"

# Nom de base simple seulement : il sert aussi dans la chaîne de connexion de l'outil de migration.
if [[ ! "$BASE" =~ ^[a-z_][a-z0-9_]{0,62}$ ]]; then
  echo "Nom de base refusé : $BASE (minuscules, chiffres et soulignés)." >&2
  exit 2
fi

# Le nom passe par une variable psql, jamais collé dans le texte SQL.
if ! psql -d postgres -v ON_ERROR_STOP=1 -v base="$BASE" -At <<'SQL' | grep -q 1
SELECT 1 FROM pg_catalog.pg_database WHERE datname = :'base';
SQL
then
  createdb "$BASE"
fi

WALLETFLOW_MIGRATIONS_CONNEXION="Host=localhost;Database=$BASE;Username=$SUPER" \
  dotnet run --project src/Host/WalletFlow.Database -- appliquer

psql -d postgres -v ON_ERROR_STOP=1 -c "ALTER ROLE walletflow_api WITH LOGIN; ALTER ROLE walletflow_systeme WITH LOGIN;"
echo "Base $BASE prête."
