#!/usr/bin/env bash
# Contrôle après import, depuis l'extérieur : Keycloak doit refuser le texte public « ${KC_ADMIN_CLIENT_SECRET} »
# comme secret du client walletflow-api-admin. Un realm déjà importé avec ce texte n'est jamais corrigé par
# un nouvel import : il faut alors régénérer le secret dans la console d'administration.
# Usage : keycloak/verifier-secret-importe.sh https://auth.exemple.fr
# Sortie 0 si le texte public est refusé, 1 s'il donne un jeton, 2 si la réponse est inattendue.
set -euo pipefail

base="${1:?Adresse de Keycloak attendue, par exemple https://auth.exemple.fr}"
code=$(curl -sS -o /dev/null -w '%{http_code}' --max-time 10 \
  --data-urlencode 'grant_type=client_credentials' \
  --data-urlencode 'client_id=walletflow-api-admin' \
  --data-urlencode 'client_secret=${KC_ADMIN_CLIENT_SECRET}' \
  "${base%/}/realms/walletflow/protocol/openid-connect/token")

case "$code" in
  401 | 400) echo "Le texte public est refusé : le secret importé n'est pas celui du dépôt." ;;
  200) echo "DANGER : le texte public du dépôt donne un jeton. Régénérez le secret du client walletflow-api-admin." >&2; exit 1 ;;
  *) echo "Réponse inattendue de Keycloak ($code) : contrôle impossible." >&2; exit 2 ;;
esac
