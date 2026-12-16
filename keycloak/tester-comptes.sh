#!/usr/bin/env bash
# Rejoue l'inscription, la connexion et la suppression d'un compte dans un vrai Keycloak, avec l'API réelle
# (ComptesKeycloakTests). Échoue si un seul de ces tests est ignoré ou introuvable.
# Keycloak doit avoir importé keycloak/walletflow-realm.json avec ces réglages, ceux de
# keycloak/demarrer-keycloak-local.sh : HTTP accepté en local (KC_SSL_REQUIRED=external) et e-mails envoyés sans TLS
# ni authentification sur localhost, port KC_SMTP_PORT (1025 par défaut), où les tests les reçoivent.
# Usage : keycloak/tester-comptes.sh http://localhost:8180
# KC_ADMIN_CLIENT_SECRET : secret du client walletflow-api-admin ; lu dans .outils/keycloak.env s'il n'est pas donné.
# PostgreSQL : WALLETFLOW_TESTS_PG, comme pour les autres tests d'intégration.
# CONFIGURATION : Debug par défaut.
set -euo pipefail

export WALLETFLOW_TESTS_KEYCLOAK="${1:?Adresse de Keycloak attendue, par exemple http://localhost:8180}"
cd "$(dirname "$0")/.."
if [ -z "${KC_ADMIN_CLIENT_SECRET:-}" ] && [ -f .outils/keycloak.env ]; then
  KC_ADMIN_CLIENT_SECRET="$(sed -n 's/^KC_ADMIN_CLIENT_SECRET=//p' .outils/keycloak.env)"
fi
: "${KC_ADMIN_CLIENT_SECRET:?}"
export KC_ADMIN_CLIENT_SECRET

journal="$(mktemp)"
trap 'rm -f "$journal"' EXIT
dotnet run --project tests/WalletFlow.IntegrationTests -c "${CONFIGURATION:-Debug}" -- \
  -class WalletFlow.IntegrationTests.Users.ComptesKeycloakTests -failSkips -noColor | tee "$journal"

# Une classe renommée ne lancerait aucun test, et le lanceur ne le signale pas.
if ! grep -qE 'Total: [1-9]' "$journal"; then
  echo "Aucun test lancé : ComptesKeycloakTests est introuvable." >&2
  exit 1
fi
