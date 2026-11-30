#!/usr/bin/env bash
# Premier démarrage de la base de compose.yaml : applique toutes les migrations (database/migrate.sh), puis donne au rôle de
# l'API le mot de passe de WALLETFLOW_APP_PASSWORD. Le mot de passe passe par une variable de psql, jamais par la ligne de
# commande ni par un fichier du dépôt.
set -euo pipefail

PGDATABASE="$POSTGRES_DB" PGUSER="$POSTGRES_USER" /walletflow/database/migrate.sh

psql -X -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -v mot_de_passe="$WALLETFLOW_APP_PASSWORD" <<'SQL'
ALTER ROLE walletflow_app PASSWORD :'mot_de_passe';
SQL
