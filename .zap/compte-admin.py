#!/usr/bin/env python3
# Prépare et tient le compte d'administrateur avec lequel OWASP ZAP attaque l'API dans la CI (voir le job « Image Docker » de
# .github/workflows/ci.yml). Sans lui, ZAP n'atteint que les routes publiques : toutes les autres répondent 401, et seraient
# donc attaquées sans jamais être lues.
#
# Le compte vit dans le Keycloak de test de la CI, en HTTPS, et l'API ne reconnaît que ses jetons d'accès (SS §3). Il se
# connecte comme l'application : la page de connexion de Keycloak, PKCE S256, puis l'échange du code par le client
# walletflow-mobile. Un mot de passe envoyé tel quel (flux direct) ne convient pas : Keycloak 26.8 ne met pas alors auth_time
# dans le jeton, et l'API le refuse.
#
# Les temps, dans l'ordre de la CI :
#   creer       chez Keycloak : crée le compte, adresse confirmée, puis le connecte en activant sa double authentification
#               (l'administration l'exige). Écrit le compte et ses jetons dans un fichier, et le secret du client
#               walletflow-serveur, que l'API reçoit, dans un autre.
#   connecter   sur l'API : crée le profil sur une instance, enregistre l'installation sur l'autre, puis écrit les en-têtes
#               fixes de l'attaque et le jeton d'accès dans le dossier de ZAP. Le rôle d'administrateur se donne ensuite par
#               SQL, avec fn_changer_role.
#   verifier    sur chaque instance donnée : l'administration répond le code attendu (200 avec le rôle, 403 une fois retiré).
#   attendre    attend que la connexion ait plus de 5 minutes, puis vérifie que l'export est refusé faute de connexion
#               récente. Ainsi, ZAP ne peut ni supprimer son compte, ni retirer sa double authentification, qui demandent la
#               même connexion récente : il les attaque sans pouvoir les faire.
#   rafraichir  pendant l'attaque : un jeton d'accès ne vit que 5 minutes ; celui du dossier de ZAP est renouvelé chaque
#               minute, jusqu'à l'arrêt du processus. Tenue par la session de Keycloak, la connexion garde son auth_time.
#   couverture  après l'attaque : les codes de réponse relevés par ZAP prouvent qu'il a attaqué avec un jeton accepté. Sans
#               jeton, toutes les routes connectées répondraient 401 et ZAP n'y trouverait rien : la CI passerait sans avoir
#               rien attaqué.
#
# Le mot de passe de l'administrateur de Keycloak (realm master) vient de KEYCLOAK_ADMIN_PASSWORD. Seule la bibliothèque standard
# de Python sert. Rien de secret n'est écrit sur la sortie : le compte, ses jetons et le secret ne vont que dans leurs fichiers.
import argparse
import base64
import hashlib
import hmac
import html
import html.parser
import http.cookiejar
import json
import os
import secrets
import signal
import ssl
import struct
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

REALM = "walletflow"
MOBILE_CLIENT = "walletflow-mobile"
SERVER_CLIENT = "walletflow-serveur"
REDIRECT_URI = "walletflow://auth/callback"
APP_SCHEME = "walletflow://"
FORWARDED_PROTOCOL_HEADER = "X-Forwarded-Proto"
INSTALLATION_HEADER = "X-Installation-Id"
RECENT_LOGIN_SECONDS = 5 * 60
# La tolérance d'horloge de l'API sur les jetons, plus une marge : passé ce délai, la connexion n'est plus récente.
OLD_LOGIN_MARGIN_SECONDS = 30 + 15
REFRESH_EVERY_SECONDS = 60
MAXIMUM_REFRESH_FAILURES = 3
# Seules les routes à connexion récente répondent 401 au compte de l'attaque : bien moins de 1 % des réponses.
MAXIMUM_REFUSED_SHARE = 0.01
MINIMUM_SUCCESSES = 50


# Arrête le script sur une erreur, en disant laquelle.
def fail(message):
    print("ÉCHEC : " + message, file=sys.stderr)
    sys.exit(1)


# Lit un fichier JSON, ou arrête le script s'il manque : une étape d'avant n'a pas abouti.
def read_json(path):
    try:
        with open(path, encoding="utf-8") as source:
            return json.load(source)
    except FileNotFoundError:
        fail(path + " n'existe pas : une étape d'avant n'a pas abouti.")


# Écrit un fichier d'un coup, avec ces droits : un lecteur ne voit jamais un fichier à moitié écrit.
def write_file(path, text, mode):
    temporary = path + ".tmp"
    with open(temporary, "w", encoding="utf-8") as output:
        output.write(text)
    os.chmod(temporary, mode)
    os.replace(temporary, path)


# Lit la charge utile d'un JWT, sans vérifier sa signature : Keycloak l'a signée, et le script lit seulement ses dates.
def jwt_payload(token):
    payload = token.split(".")[1]
    return json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))


# Calcule le code d'une application d'authentification pour cette période (RFC 6238, SHA-1, 6 chiffres), comme le realm.
def authenticator_code(secret, period):
    digest = hmac.new(secret.encode(), struct.pack(">Q", period), hashlib.sha1).digest()
    offset = digest[-1] & 0x0F
    return f"{(struct.unpack('>I', digest[offset:offset + 4])[0] & 0x7FFFFFFF) % 1_000_000:06d}"


# Lit les formulaires d'une page de Keycloak : identifiant, adresse d'envoi et champs, sans les cases à cocher ni les boutons.
class FormReader(html.parser.HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.forms = {}
        self.current = None

    # Ouvre un formulaire, ou lit un de ses champs.
    def handle_starttag(self, tag, attrs):
        attributes = dict(attrs)
        if tag == "form":
            self.current = {"action": attributes.get("action") or "", "fields": {}}
            self.forms.setdefault(attributes.get("id"), self.current)
        elif tag in ("input", "textarea") and self.current is not None and attributes.get("name"):
            if (attributes.get("type") or "").lower() not in ("checkbox", "submit", "button"):
                self.current["fields"][attributes["name"]] = attributes.get("value") or ""

    # Ferme un formulaire.
    def handle_endtag(self, tag):
        if tag == "form":
            self.current = None


# Un navigateur sans JavaScript, en HTTPS avec l'autorité de la CI, qui garde ses cookies et s'arrête à l'adresse de retour de
# l'application.
class Browser:
    # Ne suit aucune redirection : request les suit elle-même.
    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, headers, newurl):
            return None

    def __init__(self, context):
        self.opener = urllib.request.build_opener(
            urllib.request.HTTPSHandler(context=context),
            urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()),
            Browser.NoRedirect())

    # Envoie une requête et suit les redirections. Renvoie l'adresse finale, le code et le corps, ou l'adresse de retour de
    # l'application quand Keycloak y renvoie.
    def request(self, url, data=None):
        for _ in range(15):
            body = urllib.parse.urlencode(data).encode() if data is not None else None
            try:
                with self.opener.open(urllib.request.Request(url, data=body), timeout=30) as response:
                    return url, response.status, response.read().decode("utf-8", errors="replace")
            except urllib.error.HTTPError as error:
                location = error.headers.get("Location")
                if error.code not in (301, 302, 303, 307) or not location:
                    return url, error.code, error.read().decode("utf-8", errors="replace")
                url, data = urllib.parse.urljoin(url, location), None
                if url.startswith(APP_SCHEME):
                    return url, error.code, ""
        fail("trop de redirections depuis " + url)

    # Envoie ce formulaire de la page, avec ses champs cachés et ceux donnés.
    def submit(self, page, form_id, values):
        url, status, body = page
        reader = FormReader()
        reader.feed(body)
        form = reader.forms.get(form_id)
        if form is None:
            fail("formulaire " + form_id + " absent de la page de Keycloak (HTTP " + str(status) + ").")
        data = dict(form["fields"])
        data.update(values)
        return self.request(urllib.parse.urljoin(url, html.unescape(form["action"])), data)


# Le Keycloak de test : son adresse, et le contexte HTTPS qui reconnaît son certificat par l'autorité de la CI.
class Keycloak:
    def __init__(self, address, ca_file):
        self.address = address.rstrip("/")
        self.context = ssl.create_default_context(cafile=ca_file)

    # Envoie une requête à Keycloak et renvoie le code et la réponse JSON, même en erreur.
    def call(self, method, path, form=None, body=None, token=None):
        headers = {"Authorization": "Bearer " + token} if token else {}
        data = None
        if form is not None:
            data = urllib.parse.urlencode(form).encode()
        elif body is not None:
            data = json.dumps(body).encode()
            headers["Content-Type"] = "application/json"
        request = urllib.request.Request(self.address + path, data=data, method=method, headers=headers)
        try:
            with urllib.request.urlopen(request, timeout=30, context=self.context) as response:
                status, text, location = response.status, response.read(), response.headers.get("Location")
        except urllib.error.HTTPError as error:
            status, text, location = error.code, error.read(), error.headers.get("Location")
        try:
            answer = json.loads(text) if text else None
        except json.JSONDecodeError:
            answer = {"brut": text.decode(errors="replace")[:200]}
        return status, answer, location

    # Demande des jetons au realm de WalletFlow.
    def tokens(self, form):
        return self.call("POST", "/realms/" + REALM + "/protocol/openid-connect/token", form=form)

    # Connecte l'administrateur temporaire de Keycloak (realm master) et renvoie son jeton.
    def admin_token(self):
        password = os.environ.get("KEYCLOAK_ADMIN_PASSWORD")
        if not password:
            fail("KEYCLOAK_ADMIN_PASSWORD manque.")
        status, answer, _ = self.call("POST", "/realms/master/protocol/openid-connect/token", form={
            "grant_type": "password", "client_id": "admin-cli", "username": "admin", "password": password})
        if status != 200:
            fail("Keycloak refuse la connexion de son administrateur (HTTP " + str(status) + ").")
        return answer["access_token"]


# Renouvelle les jetons du compte avec son jeton de rafraîchissement, que Keycloak change à chaque fois, et garde les nouveaux
# dans le fichier du compte. Renvoie le compte à jour, ou None si Keycloak refuse : la session est fermée.
def refresh(account_file, keycloak):
    account = read_json(account_file)
    status, answer, _ = keycloak.tokens({"grant_type": "refresh_token", "client_id": MOBILE_CLIENT,
                                         "refresh_token": account["refreshToken"]})
    if status != 200:
        print("Keycloak refuse le rafraîchissement (HTTP " + str(status) + ", " + str((answer or {}).get("error")) + ").",
              file=sys.stderr)
        return None
    account["accessToken"] = answer["access_token"]
    account["refreshToken"] = answer["refresh_token"]
    write_file(account_file, json.dumps(account), 0o600)
    return account


# Renouvelle les jetons, ou arrête le script si Keycloak refuse.
def fresh_account(arguments):
    stored = read_json(arguments.account)
    account = refresh(arguments.account, Keycloak(stored["keycloak"], stored["ca"]))
    if account is None:
        fail("la session Keycloak du compte de l'attaque est fermée.")
    return account


# Envoie une requête à l'API avec le jeton du compte, et renvoie le code et le corps JSON. L'API de la CI n'écoute qu'en HTTP,
# comme derrière son proxy inverse : la requête se dit donc arrivée en HTTPS, comme le dirait le proxy, que l'API croit depuis
# l'adresse locale.
def call_api(api, method, path, account, body=None):
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(api + path, data=data, method=method, headers={
        "Authorization": "Bearer " + account["accessToken"],
        INSTALLATION_HEADER: account["installationId"],
        FORWARDED_PROTOCOL_HEADER: "https"})
    if data is not None:
        request.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            status, text = response.status, response.read().decode("utf-8")
    except urllib.error.HTTPError as error:
        status, text = error.code, error.read().decode("utf-8")
    return status, json.loads(text) if text else None


# Vérifie le code d'une réponse de l'API, ou arrête le script en disant ce qu'elle a répondu.
def expect(status, answer, expected, what):
    if status != expected:
        fail(what + " a répondu " + str(status) + " au lieu de " + str(expected) + " : " + json.dumps(answer)[:300])


# Premier temps, chez Keycloak : crée le compte, active sa double authentification en se connectant, et garde ses jetons.
def create(arguments):
    keycloak = Keycloak(arguments.keycloak, arguments.ca)
    admin_token = keycloak.admin_token()
    email = "zap-admin-" + secrets.token_hex(4) + "@walletflow.test"
    # 12 à 128 caractères, avec majuscule, minuscule, chiffre et caractère spécial, comme le veut le realm.
    password = "Zap-" + secrets.token_urlsafe(24) + "-Aa9"
    status, answer, _ = keycloak.call("POST", "/admin/realms/" + REALM + "/users", token=admin_token, body={
        "username": email, "email": email, "enabled": True, "emailVerified": True,
        "credentials": [{"type": "password", "value": password, "temporary": False}]})
    if status != 201:
        fail("Keycloak n'a pas créé le compte de l'attaque (HTTP " + str(status) + ") : " + json.dumps(answer)[:300])

    # La page de connexion de l'application, qui demande en plus d'activer la double authentification (kc_action).
    browser = Browser(keycloak.context)
    verifier = secrets.token_urlsafe(48)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    page = browser.request(keycloak.address + "/realms/" + REALM + "/protocol/openid-connect/auth?" + urllib.parse.urlencode({
        "client_id": MOBILE_CLIENT, "redirect_uri": REDIRECT_URI, "response_type": "code", "scope": "openid",
        "state": secrets.token_urlsafe(12), "code_challenge": challenge, "code_challenge_method": "S256",
        "kc_action": "CONFIGURE_TOTP"}))
    page = browser.submit(page, "kc-form-login", {"username": email, "password": password})
    reader = FormReader()
    reader.feed(page[2])
    otp_secret = reader.forms.get("kc-totp-settings-form", {}).get("fields", {}).get("totpSecret")
    if not otp_secret:
        fail("Keycloak ne propose pas d'activer la double authentification (HTTP " + str(page[1]) + ").")
    page = browser.submit(page, "kc-totp-settings-form", {
        "totp": authenticator_code(otp_secret, int(time.time()) // 30), "userLabel": "ZAP"})
    if not page[0].startswith(APP_SCHEME):
        page = browser.submit(page, "kc-recovery-codes-settings-form", {"kcRecoveryCodesConfirmationCheck": "on"})
    if not page[0].startswith(APP_SCHEME):
        fail("Keycloak n'a pas renvoyé vers l'application après la double authentification (HTTP " + str(page[1]) + ").")

    code = urllib.parse.parse_qs(urllib.parse.urlparse(page[0]).query).get("code", [""])[0]
    status, tokens, _ = keycloak.tokens({"grant_type": "authorization_code", "client_id": MOBILE_CLIENT,
                                         "redirect_uri": REDIRECT_URI, "code": code, "code_verifier": verifier})
    if status != 200:
        fail("Keycloak n'a pas échangé le code de connexion (HTTP " + str(status) + ").")
    if "auth_time" not in jwt_payload(tokens["access_token"]):
        fail("le jeton d'accès n'a pas auth_time : l'API le refuserait.")

    status, clients, _ = keycloak.call("GET", "/admin/realms/" + REALM + "/clients?clientId=" + SERVER_CLIENT, token=admin_token)
    status, server_secret, _ = keycloak.call(
        "GET", "/admin/realms/" + REALM + "/clients/" + clients[0]["id"] + "/client-secret", token=admin_token)
    if status != 200 or not server_secret.get("value"):
        fail("le secret du client " + SERVER_CLIENT + " est illisible (HTTP " + str(status) + ").")

    write_file(arguments.server_secret, server_secret["value"], 0o600)
    write_file(arguments.account, json.dumps({
        "email": email, "keycloak": keycloak.address, "ca": arguments.ca, "installationId": str(uuid.uuid4()),
        "accessToken": tokens["access_token"], "refreshToken": tokens["refresh_token"]}), 0o600)
    print("Compte de l'attaque créé chez Keycloak, double authentification active, connecté par le flux par code : " + email)


# Deuxième temps, sur l'API : crée le profil sur une instance, enregistre l'installation sur l'autre, puis prépare ZAP.
def connect(arguments):
    account = fresh_account(arguments)
    status, answer = call_api(arguments.api, "POST", "/api/account/profile", account,
                              {"acceptsTerms": True, "confirmsAdult": True})
    expect(status, answer, 200, "POST api/account/profile")
    status, answer = call_api(arguments.other_api, "PUT", "/api/devices/" + account["installationId"], account)
    expect(status, answer, 204, "PUT api/devices/{installationId}")

    write_file(arguments.headers, json.dumps({INSTALLATION_HEADER: account["installationId"],
                                              FORWARDED_PROTOCOL_HEADER: "https"}), 0o644)
    write_file(arguments.token_file, account["accessToken"], 0o644)
    print("Profil créé sur une instance, installation enregistrée sur l'autre ; en-têtes et jeton prêts pour ZAP.")


# Vérifie que chaque instance donne à l'administration le code attendu, avec un jeton neuf.
def verify(arguments):
    account = fresh_account(arguments)
    for api in arguments.api:
        status, answer = call_api(api, "GET", "/api/admin/statistics", account)
        expect(status, answer, arguments.expected, "GET api/admin/statistics sur " + api)
    print("L'administration répond " + str(arguments.expected) + " sur " + ", ".join(arguments.api) + ".")


# Attend que la connexion du compte ne soit plus récente, puis vérifie qu'une action sensible est refusée pour cette raison.
def wait_until_old(arguments):
    account = fresh_account(arguments)
    age = time.time() - jwt_payload(account["accessToken"])["auth_time"]
    remaining = RECENT_LOGIN_SECONDS + OLD_LOGIN_MARGIN_SECONDS - age
    if remaining > 0:
        print("La connexion a " + str(int(age)) + " secondes : attente de " + str(int(remaining)) + " secondes.")
        time.sleep(remaining)

    account = fresh_account(arguments)
    status, answer = call_api(arguments.api, "POST", "/api/account/export", account)
    expect(status, answer, 401, "POST api/account/export avec une connexion de plus de 5 minutes")
    if "reauthenticationRequired" not in ((answer or {}).get("errors") or {}):
        fail("l'export est refusé, mais pas faute de connexion récente : " + json.dumps(answer)[:300])
    write_file(arguments.token_file, account["accessToken"], 0o644)
    print("La connexion n'est plus récente : suppression du compte et retrait de la double authentification impossibles.")


# Pendant l'attaque : renouvelle le jeton du dossier de ZAP chaque minute, jusqu'à SIGTERM. S'arrête en échec si Keycloak
# ferme la session, ou ne répond pas plusieurs fois de suite.
def keep_fresh(arguments):
    stored = read_json(arguments.account)
    keycloak = Keycloak(stored["keycloak"], stored["ca"])
    refreshed = 0
    failures = 0

    # Écrit le bilan et s'arrête, à l'arrêt demandé par la CI.
    def stop(signal_number, frame):
        print("Jeton de ZAP renouvelé " + str(refreshed) + " fois pendant l'attaque.")
        sys.exit(0)

    signal.signal(signal.SIGTERM, stop)
    while True:
        try:
            account = refresh(arguments.account, keycloak)
            if account is None:
                fail("la session Keycloak de l'attaque s'est fermée pendant l'attaque.")
            write_file(arguments.token_file, account["accessToken"], 0o644)
            refreshed += 1
            failures = 0
        except (urllib.error.URLError, OSError) as error:
            failures += 1
            print("Keycloak ne répond pas au rafraîchissement : " + repr(error), file=sys.stderr)
            if failures >= MAXIMUM_REFRESH_FAILURES:
                fail("Keycloak n'a pas répondu " + str(failures) + " fois de suite.")
        time.sleep(REFRESH_EVERY_SECONDS)


# Additionne les réponses par code de ce relevé de ZAP (« stats.code.200 » : nombre), où qu'elles soient rangées.
def count_codes(node, counts):
    if isinstance(node, dict):
        for key, value in node.items():
            if key.startswith("stats.code."):
                code = int(key[len("stats.code."):])
                counts[code] = counts.get(code, 0) + int(value)
            else:
                count_codes(value, counts)
    elif isinstance(node, list):
        for item in node:
            count_codes(item, counts)
    return counts


# Après l'attaque : vérifie que ZAP a attaqué avec un jeton accepté, d'après ses réponses par code.
def check_coverage(arguments):
    counts = count_codes(read_json(arguments.codes), {})
    total = sum(counts.values())
    refused = counts.get(401, 0)
    successes = sum(count for code, count in counts.items() if 200 <= code < 300)
    print("Réponses relevées par ZAP : " + str(total) + ", dont " + str(successes) + " réussies et " + str(refused) + " refusées (401).")
    if refused > total * MAXIMUM_REFUSED_SHARE:
        fail("trop de 401 : une partie de l'attaque s'est faite sans jeton accepté.")
    if successes < MINIMUM_SUCCESSES:
        fail("moins de " + str(MINIMUM_SUCCESSES) + " réponses réussies : l'attaque n'a presque rien atteint.")
    print("ZAP a attaqué avec le jeton du compte accepté, du début à la fin.")


# Lit la commande et ses réglages.
def main():
    parser = argparse.ArgumentParser(description="Prépare et tient le compte d'administrateur d'OWASP ZAP.")
    commands = parser.add_subparsers(dest="command", required=True)

    create_command = commands.add_parser("creer", help="chez Keycloak")
    create_command.add_argument("--keycloak", required=True, help="adresse de Keycloak, comme https://localhost:8443")
    create_command.add_argument("--ca", required=True, help="certificat de l'autorité qui a signé celui de Keycloak")
    create_command.add_argument("--account", required=True, help="fichier où écrire le compte et ses jetons")
    create_command.add_argument("--server-secret", required=True, help="fichier où écrire le secret de walletflow-serveur")
    create_command.set_defaults(run=create)

    connect_command = commands.add_parser("connecter", help="sur deux instances de l'API")
    connect_command.add_argument("--account", required=True, help="fichier du compte, écrit par creer")
    connect_command.add_argument("--api", required=True, help="instance qui crée le profil, comme http://localhost:8080")
    connect_command.add_argument("--other-api", required=True, help="instance qui enregistre l'installation")
    connect_command.add_argument("--headers", required=True, help="fichier où écrire les en-têtes fixes de ZAP")
    connect_command.add_argument("--token-file", required=True, help="fichier où écrire le jeton d'accès de ZAP")
    connect_command.set_defaults(run=connect)

    verify_command = commands.add_parser("verifier", help="sur une ou plusieurs instances de l'API")
    verify_command.add_argument("--account", required=True, help="fichier du compte, écrit par creer")
    verify_command.add_argument("--api", required=True, action="append", help="instance à vérifier, à répéter")
    verify_command.add_argument("--expected", type=int, default=200, help="code attendu de l'administration")
    verify_command.set_defaults(run=verify)

    wait_command = commands.add_parser("attendre", help="avant l'attaque")
    wait_command.add_argument("--account", required=True, help="fichier du compte, écrit par creer")
    wait_command.add_argument("--api", required=True, help="instance qui doit refuser l'export")
    wait_command.add_argument("--token-file", required=True, help="fichier du jeton d'accès de ZAP")
    wait_command.set_defaults(run=wait_until_old)

    refresh_command = commands.add_parser("rafraichir", help="pendant l'attaque, jusqu'à SIGTERM")
    refresh_command.add_argument("--account", required=True, help="fichier du compte, écrit par creer")
    refresh_command.add_argument("--token-file", required=True, help="fichier du jeton d'accès de ZAP")
    refresh_command.set_defaults(run=keep_fresh)

    coverage_command = commands.add_parser("couverture", help="après l'attaque")
    coverage_command.add_argument("--codes", required=True, help="réponses par code relevées par ZAP (codes.json)")
    coverage_command.set_defaults(run=check_coverage)

    arguments = parser.parse_args()
    arguments.run(arguments)


if __name__ == "__main__":
    main()
