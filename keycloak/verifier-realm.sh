#!/usr/bin/env bash
# Relit par l'API d'administration les réglages de sécurité du realm walletflow, tel que Keycloak l'a importé : un
# fichier qui ne s'importe plus comme prévu, ou un réglage perdu, est signalé. Les valeurs attendues sont celles
# du fichier versionné, ou celles des variables qui les remplacent à l'import (KC_SSL_REQUIRED, KC_SMTP_STARTTLS,
# KC_SMTP_AUTH), comme le fait keycloak/demarrer-keycloak-local.sh.
# Usage : keycloak/verifier-realm.sh https://auth.exemple.fr
# Keycloak local de keycloak/demarrer-keycloak-local.sh, importé avec ses réglages locaux :
#   KC_SSL_REQUIRED=external KC_SMTP_STARTTLS=false KC_SMTP_AUTH=false keycloak/verifier-realm.sh http://localhost:8180
# Variables : KC_BOOTSTRAP_ADMIN_USERNAME et KC_BOOTSTRAP_ADMIN_PASSWORD (administrateur du realm master),
# KC_ADMIN_CLIENT_SECRET (secret attendu du client walletflow-api-admin).
# Sortie 0 si tout est conforme, 1 sinon (chaque écart est listé), 2 si Keycloak ne répond pas comme prévu.
set -euo pipefail

base="${1:?Adresse de Keycloak attendue, par exemple http://localhost:8180}"
base="${base%/}"
: "${KC_BOOTSTRAP_ADMIN_USERNAME:?}" "${KC_BOOTSTRAP_ADMIN_PASSWORD:?}" "${KC_ADMIN_CLIENT_SECRET:?}"

dossier="$(mktemp -d)"
trap 'rm -rf "$dossier"' EXIT

# Jeton d'administration : le mot de passe passe par l'entrée standard, jamais par la ligne de commande.
if ! printf '%s' "$KC_BOOTSTRAP_ADMIN_PASSWORD" | curl -sS --fail --max-time 10 \
  --data-urlencode grant_type=password \
  --data-urlencode client_id=admin-cli \
  --data-urlencode "username=$KC_BOOTSTRAP_ADMIN_USERNAME" \
  --data-urlencode password@- \
  -o "$dossier/jeton.json" \
  "$base/realms/master/protocol/openid-connect/token"; then
  echo "Jeton d'administration refusé par $base." >&2
  exit 2
fi
python3 -I -c 'import json, sys; print("Authorization: Bearer " + json.load(open(sys.argv[1]))["access_token"])' \
  "$dossier/jeton.json" > "$dossier/entete"

# Lit une ressource de l'API d'administration du realm dans un fichier du dossier temporaire.
lire() {
  curl -sS --fail --max-time 10 -H "@$dossier/entete" -o "$dossier/$1" "$base/admin/realms/walletflow$2" \
    || { echo "Lecture de $2 impossible." >&2; exit 2; }
}

lire realm.json ""
lire clients.json "/clients"
id_admin="$(python3 -I -c 'import json, sys; print(next(c["id"] for c in json.load(open(sys.argv[1])) if c["clientId"] == "walletflow-api-admin"))' "$dossier/clients.json")"
lire secret.json "/clients/$id_admin/client-secret"
lire compte-service.json "/clients/$id_admin/service-account-user"
id_compte="$(python3 -I -c 'import json, sys; print(json.load(open(sys.argv[1]))["id"])' "$dossier/compte-service.json")"
lire roles.json "/users/$id_compte/role-mappings"

KC_SSL_ATTENDU="${KC_SSL_REQUIRED:-all}" \
KC_STARTTLS_ATTENDU="${KC_SMTP_STARTTLS:-true}" \
KC_AUTH_ATTENDU="${KC_SMTP_AUTH:-true}" \
python3 -I - "$dossier" <<'PYTHON'
import json, os, sys

dossier = sys.argv[1]
def charger(nom):
    with open(os.path.join(dossier, nom), encoding="utf-8") as f:
        return json.load(f)

realm = charger("realm.json")
clients = {c["clientId"]: c for c in charger("clients.json")}
secret = charger("secret.json").get("value")
roles = charger("roles.json")
ecarts = []

def egal(nom, obtenu, attendu):
    if obtenu != attendu:
        ecarts.append(f"{nom} : {obtenu!r} au lieu de {attendu!r}")

egal("sslRequired", realm.get("sslRequired"), os.environ["KC_SSL_ATTENDU"])
politique = realm.get("passwordPolicy", "")
for regle in ("length(12)", "maxLength(128)", "notUsername", "notEmail"):
    if regle not in politique:
        ecarts.append(f"passwordPolicy sans {regle} : {politique!r}")
# RG-USR-02 : bloqué 15 minutes après 5 échecs consécutifs.
for nom, attendu in (("bruteForceProtected", True), ("permanentLockout", False), ("failureFactor", 5),
                     ("waitIncrementSeconds", 900), ("maxFailureWaitSeconds", 900),
                     ("registrationEmailAsUsername", True), ("verifyEmail", True), ("duplicateEmailsAllowed", False),
                     ("revokeRefreshToken", True), ("refreshTokenMaxReuse", 0),
                     ("eventsEnabled", True), ("eventsExpiration", 15552000),
                     ("adminEventsEnabled", True), ("adminEventsDetailsEnabled", False)):
    egal(nom, realm.get(nom), attendu)
egal("adminEventsExpiration", (realm.get("attributes") or {}).get("adminEventsExpiration"), "15552000")
if "jboss-logging" in (realm.get("eventsListeners") or []):
    ecarts.append("eventsListeners : les événements (adresses e-mail comprises) partiraient dans le journal du serveur")
smtp = realm.get("smtpServer") or {}
egal("smtpServer.starttls", smtp.get("starttls"), os.environ["KC_STARTTLS_ATTENDU"])
egal("smtpServer.auth", smtp.get("auth"), os.environ["KC_AUTH_ATTENDU"])

mobile = clients.get("walletflow-mobile", {})
for nom, attendu in (("publicClient", True), ("standardFlowEnabled", True), ("implicitFlowEnabled", False),
                     ("directAccessGrantsEnabled", False), ("fullScopeAllowed", False)):
    egal("walletflow-mobile." + nom, mobile.get(nom), attendu)
egal("walletflow-mobile PKCE", (mobile.get("attributes") or {}).get("pkce.code.challenge.method"), "S256")
if any("*" in uri for uri in mobile.get("redirectUris") or []):
    ecarts.append("walletflow-mobile.redirectUris contient un joker")

admin = clients.get("walletflow-api-admin", {})
for nom, attendu in (("publicClient", False), ("serviceAccountsEnabled", True), ("standardFlowEnabled", False),
                     ("directAccessGrantsEnabled", False), ("implicitFlowEnabled", False)):
    egal("walletflow-api-admin." + nom, admin.get(nom), attendu)
if secret != os.environ["KC_ADMIN_CLIENT_SECRET"]:
    ecarts.append("secret de walletflow-api-admin : ce n'est pas celui de KC_ADMIN_CLIENT_SECRET")
gestion = (roles.get("clientMappings") or {}).get("realm-management", {}).get("mappings", [])
egal("rôles de realm-management du compte de service", sorted(r["name"] for r in gestion), ["manage-users"])

for ecart in ecarts:
    print("Écart : " + ecart)
if ecarts:
    sys.exit(1)
print("Realm walletflow conforme.")
PYTHON
