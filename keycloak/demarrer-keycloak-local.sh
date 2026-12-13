#!/usr/bin/env bash
# Lance Keycloak en local (sans Docker) sur http://localhost:8180, avec sa propre base PostgreSQL
# (walletflow_keycloak_dev, ou KC_BASE_LOCALE) et le realm versionné keycloak/walletflow-realm.json.
# Keycloak est attendu dans .outils/keycloak-<version de KC_VERSION> (dossier ignoré par git), Java 21 via Homebrew.
# Les secrets locaux (administrateur, client de service) sont générés au premier lancement dans
# .outils/keycloak.env, jamais dans le dépôt ; un secret de client absent de ce fichier y est ajouté, et
# l'import est refusé si le secret ne convient pas.
# Le realm n'est importé que dans une base neuve : Keycloak ignore le fichier quand le realm existe déjà. Pour
# repartir du fichier versionné, lancer avec --reinitialiser en premier argument : la base locale de Keycloak
# est supprimée puis recréée, et ses comptes de test sont perdus.
# Les autres arguments sont passés à Keycloak (ex. --log-level).
set -euo pipefail
cd "$(dirname "$0")/.."
KC_VERSION="${KC_VERSION:-26.8.2}"
KC_DIR=".outils/keycloak-$KC_VERSION"
BASE="${KC_BASE_LOCALE:-walletflow_keycloak_dev}"
ENV_FILE=.outils/keycloak.env

if [ ! -x "$KC_DIR/bin/kc.sh" ]; then
  echo "Keycloak $KC_VERSION introuvable dans $KC_DIR." >&2
  exit 1
fi

reinitialiser=false
if [ "${1:-}" = "--reinitialiser" ]; then
  reinitialiser=true
  shift
fi

if [ ! -f "$ENV_FILE" ]; then
  umask 077
  {
    echo "KC_BOOTSTRAP_ADMIN_USERNAME=admin-local"
    echo "KC_BOOTSTRAP_ADMIN_PASSWORD=$(openssl rand -hex 24)"
    echo "KC_ADMIN_CLIENT_SECRET=$(openssl rand -hex 32)"
  } > "$ENV_FILE"
fi
if ! grep -q '^KC_ADMIN_CLIENT_SECRET=' "$ENV_FILE"; then
  echo "KC_ADMIN_CLIENT_SECRET=$(openssl rand -hex 32)" >> "$ENV_FILE"
fi
set -a; . "$ENV_FILE"; set +a
keycloak/verifier-secret-avant-import.sh

# Réglages locaux, sur la seule machine du développeur : HTTP accepté depuis localhost (le realm exige HTTPS
# partout ailleurs), et SMTP vers un capteur de courriels sur le port 1025, sans TLS ni authentification (le realm
# exige STARTTLS et l'authentification tant que les variables KC_SMTP_* ne disent pas autre chose).
export KC_SSL_REQUIRED="${KC_SSL_REQUIRED:-external}"
export KC_SMTP_PORT="${KC_SMTP_PORT:-1025}" KC_SMTP_STARTTLS="${KC_SMTP_STARTTLS:-false}" KC_SMTP_AUTH="${KC_SMTP_AUTH:-false}"

if ! psql -d postgres -Atc "SELECT 1 FROM pg_roles WHERE rolname = 'keycloak_dev'" | grep -q 1; then
  psql -d postgres -v ON_ERROR_STOP=1 -c "CREATE ROLE keycloak_dev LOGIN"
fi
base_existe() { psql -d postgres -Atc "SELECT 1 FROM pg_database WHERE datname = '$BASE'" | grep -q 1; }
if $reinitialiser && base_existe; then
  echo "Suppression de la base locale $BASE : le realm sera réimporté depuis le fichier versionné."
  dropdb --force "$BASE"
fi
if ! base_existe; then
  createdb -O keycloak_dev "$BASE"
elif psql -d "$BASE" -Atc "SELECT 1 FROM pg_catalog.pg_tables WHERE schemaname = 'public' AND tablename = 'realm'" | grep -q 1 \
  && psql -d "$BASE" -Atc "SELECT 1 FROM public.realm WHERE name = 'walletflow'" | grep -q 1; then
  echo "Realm walletflow déjà présent dans $BASE : les changements de keycloak/walletflow-realm.json n'y sont pas appliqués."
  echo "Relancer avec --reinitialiser pour repartir du fichier (les comptes de test locaux sont perdus)."
fi

mkdir -p "$KC_DIR/data/import"
cp keycloak/walletflow-realm.json "$KC_DIR/data/import/walletflow-realm.json"

export JAVA_HOME="${JAVA_HOME_21:-/opt/homebrew/opt/openjdk@21}"
exec "$KC_DIR/bin/kc.sh" start-dev \
  --http-host 127.0.0.1 \
  --http-port 8180 \
  --http-management-host 127.0.0.1 \
  --http-management-port 9180 \
  --health-enabled true \
  --db postgres \
  --db-url "jdbc:postgresql://localhost:5432/$BASE" \
  --db-username keycloak_dev \
  --import-realm \
  "$@"
