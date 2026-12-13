#!/usr/bin/env bash
# Refuse l'import du realm si le secret du client walletflow-api-admin manque ou est faible. Sans la variable,
# Keycloak enregistrerait le texte « ${KC_ADMIN_CLIENT_SECRET} », lisible dans le dépôt, comme secret d'un
# client qui gère tous les comptes. À lancer avant tout import, en local comme en production.
# Sortie 0 si le secret convient, 1 sinon (le secret n'est jamais affiché).
set -euo pipefail

secret="${KC_ADMIN_CLIENT_SECRET-}"
refuser() {
  echo "Import du realm refusé : KC_ADMIN_CLIENT_SECRET $1." >&2
  exit 1
}

[ -n "$secret" ] || refuser "est absente ou vide"
[ "${#secret}" -ge 32 ] || refuser "fait moins de 32 caractères"
case "$secret" in
  *'${'* | *'}'*) refuser "contient un texte de substitution" ;;
  *[[:space:]]*) refuser "contient un espace" ;;
esac
echo "Secret du client walletflow-api-admin présent."
