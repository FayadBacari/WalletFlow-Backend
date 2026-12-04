#!/usr/bin/env python3
# Attaque le realm walletflow d'un Keycloak local (compose.yaml), comme le ferait un navigateur, et vérifie qu'il suit les
# règles de gestion (GR Auth) et la stratégie de sécurité.
#
# Le test ne touche pas au realm walletflow : il en crée une copie jetable, walletflow-essai, à partir du même fichier
# (keycloak/realm/realm-walletflow.json), avec des durées de blocage et de session courtes pour ne pas attendre des heures, puis
# l'efface. Le realm walletflow, lui, est seulement relu, pour vérifier ses vraies durées.
#
# Il demande un Keycloak et un Mailpit démarrés (docker compose up -d keycloak), et le mot de passe de l'administrateur
# temporaire dans KEYCLOAK_ADMIN_PASSWORD (le fichier .env de compose.yaml). Avec --sans-smtp, il arrête aussi Mailpit le
# temps de vérifier ce que voit l'utilisateur quand l'e-mail de confirmation ne peut pas partir. Seule la bibliothèque
# standard de Python sert, et rien de secret n'est écrit sur la sortie.
import argparse
import base64
import concurrent.futures
import copy
import hashlib
import hmac
import html
import html.parser
import http.cookiejar
import json
import os
import pathlib
import re
import secrets
import struct
import subprocess
import sys
import time
import unicodedata
import urllib.error
import urllib.parse
import urllib.request
import uuid

KEYCLOAK = os.environ.get("KEYCLOAK_URL", "http://localhost:8180")
MAILPIT = os.environ.get("MAILPIT_URL", "http://localhost:8025")
COMPOSE_DIRECTORY = pathlib.Path(__file__).resolve().parents[2]
REALM_FILE = COMPOSE_DIRECTORY / "keycloak" / "realm" / "realm-walletflow.json"
REAL_REALM = "walletflow"
TEST_REALM = "walletflow-essai"
CLIENT_ID = "walletflow-mobile"
REDIRECT_URI = "walletflow://auth/callback"
APP_SCHEME = "walletflow://"

# Durées courtes du realm d'essai : le blocage passe de 15 minutes à 3 secondes, son plafond de 24 heures à 7 secondes.
TEST_WAIT_INCREMENT = 3
TEST_MAX_WAIT = 7

# Mots qui trahiraient un texte de Keycloak resté tel quel : vouvoiement, ou vocabulaire qui n'est pas celui des GR.
FORBIDDEN_WORDS = re.compile(
    r"\b(vous|votre|vos|veuillez|courriel|clé d'accès|clés d'accès|récupération d'authentification|OTP)\b", re.IGNORECASE)

failures = []


# Note un contrôle réussi ou raté, sans arrêter le test : tous les écarts sortent en une fois.
def check(condition, message):
    if condition:
        print("  ok      " + message)
    else:
        print("  ÉCHEC   " + message)
        failures.append(message)


# Écrit un titre de partie.
def section(title):
    print("\n" + title)


# Lit les formulaires, les liens et le texte visible d'une page de Keycloak.
class PageReader(html.parser.HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.forms = []
        self.links = []
        self.text_parts = []
        self.skipped_depth = 0
        self.current_form = None

    # Ouvre un formulaire, un champ, un lien ou une zone sans texte visible.
    def handle_starttag(self, tag, attrs):
        attributes = dict(attrs)
        if tag in ("script", "style", "template"):
            self.skipped_depth += 1
        elif tag == "form":
            self.current_form = {"id": attributes.get("id"), "action": attributes.get("action"), "fields": {}, "checkboxes": set(),
                                 "buttons": [], "label": []}
            self.forms.append(self.current_form)
        elif tag in ("input", "button", "textarea", "select") and self.current_form is not None:
            name = attributes.get("name")
            field_type = (attributes.get("type") or "").lower()
            if name is None:
                return
            if tag == "button" or field_type == "submit":
                self.current_form["buttons"].append((name, attributes.get("value", "")))
            elif field_type == "checkbox":
                self.current_form["checkboxes"].add(name)
            else:
                self.current_form["fields"][name] = attributes.get("value", "")
        elif tag == "a" and attributes.get("href"):
            self.links.append(attributes["href"])

    # Ferme un formulaire ou une zone sans texte visible.
    def handle_endtag(self, tag):
        if tag in ("script", "style", "template") and self.skipped_depth > 0:
            self.skipped_depth -= 1
        elif tag == "form":
            self.current_form = None

    # Garde le texte visible. Le texte qui suit un formulaire, jusqu'au suivant, lui sert d'étiquette (choix de la méthode).
    def handle_data(self, data):
        if self.skipped_depth == 0 and data.strip():
            self.text_parts.append(data.strip())
            if self.current_form is None and self.forms:
                self.forms[-1]["label"].append(data.strip())


# Une réponse de Keycloak : code HTTP, adresse, en-têtes, corps, et la page lue si c'est du HTML.
class Response:
    def __init__(self, status, url, headers, body):
        self.status = status
        self.url = url
        self.headers = headers
        self.body = body
        self.reader = PageReader()
        if "html" in headers.get("Content-Type", ""):
            self.reader.feed(body.decode("utf-8", errors="replace"))

    @property
    def text(self):
        return " ".join(self.reader.text_parts)

    # Renvoie le premier formulaire dont l'identifiant est donné, ou None.
    def form(self, form_id):
        for form in self.reader.forms:
            if form["id"] == form_id:
                return form
        return None

    # Renvoie le premier lien dont l'adresse contient ce morceau, ou None.
    def link(self, fragment):
        for link in self.reader.links:
            if fragment in link:
                return html.unescape(link)
        return None


# Laisse les redirections à Browser, qui s'arrête à l'adresse de retour de l'application.
class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


# Envoie les cookies « Secure » de Keycloak à localhost même en HTTP, comme les navigateurs, qui tiennent localhost pour sûr.
class LocalhostCookiePolicy(http.cookiejar.DefaultCookiePolicy):
    def return_ok_secure(self, cookie, request):
        host = urllib.parse.urlparse(request.get_full_url()).hostname
        return host in ("localhost", "127.0.0.1") or super().return_ok_secure(cookie, request)


# Un navigateur sans JavaScript, avec ses propres cookies : chaque utilisateur du test a le sien.
class Browser:
    def __init__(self):
        self.cookies = http.cookiejar.CookieJar(LocalhostCookiePolicy())
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cookies), NoRedirect())
        self.app_redirect = None

    # Envoie une requête et suit les redirections HTTP. Une redirection vers l'application est gardée dans app_redirect.
    def request(self, url, data=None, follow=True):
        self.app_redirect = None
        for _ in range(15):
            body = urllib.parse.urlencode(data).encode() if data is not None else None
            request = urllib.request.Request(url, data=body, headers={"Accept-Language": "fr"})
            try:
                with self.opener.open(request, timeout=30) as raw:
                    return Response(raw.status, url, raw.headers, raw.read())
            except urllib.error.HTTPError as error:
                location = error.headers.get("Location")
                if error.code in (301, 302, 303, 307) and location and follow:
                    location = urllib.parse.urljoin(url, location)
                    if location.startswith(APP_SCHEME):
                        self.app_redirect = location
                        return Response(error.code, location, error.headers, b"")
                    url, data = location, None
                    continue
                return Response(error.code, url, error.headers, error.read())
        raise RuntimeError("Trop de redirections depuis " + url)

    # Envoie un formulaire de la page : ses champs cachés, plus ceux donnés.
    def submit(self, page, form_id, values=None, button=None):
        form = page.form(form_id)
        if form is None:
            raise AssertionError(f"Formulaire {form_id} absent de la page {page.url} : {page.text[:300]}")
        return self.send(page, form, values, button)

    # Envoie ce formulaire précis de la page, quand plusieurs portent le même identifiant (choix de la méthode).
    def send(self, page, form, values=None, button=None):
        data = dict(form["fields"])
        data.update(values or {})
        if button is not None:
            data[button[0]] = button[1]
        return self.request(urllib.parse.urljoin(page.url, html.unescape(form["action"])), data)


# Crée une paire PKCE S256 : le vérificateur, gardé par l'application, et son empreinte, envoyée à Keycloak.
def pkce_pair():
    verifier = secrets.token_urlsafe(48)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    return verifier, challenge


# Construit l'adresse d'autorisation de l'application mobile, avec PKCE S256, comme le ferait l'application.
def authorization_url(realm, challenge, extra=None, endpoint="auth"):
    parameters = {"client_id": CLIENT_ID, "redirect_uri": REDIRECT_URI, "response_type": "code", "scope": "openid",
                  "state": secrets.token_urlsafe(12), "code_challenge": challenge, "code_challenge_method": "S256"}
    parameters.update(extra or {})
    parameters = {key: value for key, value in parameters.items() if value is not None}
    return f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/{endpoint}?" + urllib.parse.urlencode(parameters)


# Échange le code reçu par l'application contre des jetons. Renvoie le code HTTP et la réponse JSON.
def exchange_code(realm, app_redirect, verifier):
    query = urllib.parse.parse_qs(urllib.parse.urlparse(app_redirect).query)
    data = {"grant_type": "authorization_code", "client_id": CLIENT_ID, "redirect_uri": REDIRECT_URI,
            "code": query.get("code", [""])[0]}
    if verifier is not None:
        data["code_verifier"] = verifier
    return post_json(f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/token", data)


# Envoie un formulaire et lit la réponse JSON, même en erreur.
def post_json(url, data, token=None):
    headers = {"Authorization": "Bearer " + token} if token else {}
    request = urllib.request.Request(url, data=urllib.parse.urlencode(data).encode(), headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=30) as raw:
            return raw.status, json.loads(raw.read() or b"{}")
    except urllib.error.HTTPError as error:
        body = error.read()
        try:
            return error.code, json.loads(body or b"{}")
        except json.JSONDecodeError:
            return error.code, {"brut": body.decode(errors="replace")[:200]}


# Lit la charge utile d'un JWT, sans vérifier sa signature (Keycloak l'a signé ; le test lit seulement les durées).
def jwt_payload(token):
    payload = token.split(".")[1]
    return json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))


# Calcule le code à 6 chiffres d'une application d'authentification (RFC 6238, SHA-1, 30 secondes).
def totp_code(secret, moment=None):
    counter = int((moment if moment is not None else time.time()) // 30)
    digest = hmac.new(secret.encode(), struct.pack(">Q", counter), hashlib.sha1).digest()
    offset = digest[-1] & 0x0F
    return f"{(struct.unpack('>I', digest[offset:offset + 4])[0] & 0x7FFFFFFF) % 1_000_000:06d}"


used_codes = set()


# Donne un code de l'application qui n'a jamais servi : Keycloak refuse un code déjà utilisé, et n'accepte que la période de
# 30 secondes en cours et ses voisines. Prend la période en cours ou la suivante, sinon attend la période d'après.
def unused_code(secret):
    while True:
        current = int(time.time() // 30)
        for counter in (current, current + 1):
            if (secret, counter) not in used_codes:
                used_codes.add((secret, counter))
                return totp_code(secret, counter * 30)
        time.sleep(1)


# Courbe P-256 (NIST, SEC 2) : les passkeys de Keycloak y signent en ES256. Sert à la passkey simulée, sans paquet.
P256_P = 0xFFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF
P256_A = P256_P - 3
P256_N = 0xFFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551
P256_G = (0x6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296,
          0x4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5)


# Additionne deux points de la courbe (None est le point à l'infini).
def p256_add(first, second):
    if first is None:
        return second
    if second is None:
        return first
    if first[0] == second[0] and (first[1] + second[1]) % P256_P == 0:
        return None
    if first == second:
        slope = (3 * first[0] * first[0] + P256_A) * pow(2 * first[1], -1, P256_P) % P256_P
    else:
        slope = (second[1] - first[1]) * pow(second[0] - first[0], -1, P256_P) % P256_P
    x = (slope * slope - first[0] - second[0]) % P256_P
    return x, (slope * (first[0] - x) - first[1]) % P256_P


# Multiplie un point de la courbe par un entier.
def p256_multiply(factor, point):
    result = None
    while factor:
        if factor & 1:
            result = p256_add(result, point)
        point = p256_add(point, point)
        factor >>= 1
    return result


# Encode un entier positif en DER (INTEGER).
def der_integer(value):
    data = value.to_bytes((value.bit_length() + 7) // 8 or 1, "big")
    if data[0] & 0x80:
        data = b"\x00" + data
    return b"\x02" + bytes([len(data)]) + data


# Encode une valeur en CBOR (RFC 8949) : entiers, octets, textes et dictionnaires, ce que demande WebAuthn.
def cbor(value):
    def head(major, length):
        if length < 24:
            return bytes([major << 5 | length])
        if length < 256:
            return bytes([major << 5 | 24, length])
        return bytes([major << 5 | 25]) + length.to_bytes(2, "big")

    if isinstance(value, int):
        return head(0, value) if value >= 0 else head(1, -1 - value)
    if isinstance(value, bytes):
        return head(2, len(value)) + value
    if isinstance(value, str):
        data = value.encode()
        return head(3, len(data)) + data
    return head(5, len(value)) + b"".join(cbor(key) + cbor(item) for key, item in value.items())


# Encode en base64url sans remplissage, comme les pages WebAuthn de Keycloak.
def base64url(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


# Décode du base64url, avec ou sans remplissage.
def from_base64url(text):
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


# Lit une valeur texte du script WebAuthn d'une page de Keycloak, comme « challenge : "…" ».
def webauthn_value(page, name):
    found = re.search(name + r'\s*:\s*"([^"]*)"', page.body.decode("utf-8", errors="replace"))
    return found.group(1) if found else None


# Une passkey simulée, comme celle d'un téléphone : une clé ES256 tirée au hasard, gardée « sur l'appareil », qui répond aux
# pages WebAuthn de Keycloak (création, puis connexion sans nom d'utilisateur) en vérifiant l'utilisateur (UV).
class SoftPasskey:
    def __init__(self):
        self.private_key = secrets.randbelow(P256_N - 1) + 1
        self.public_point = p256_multiply(self.private_key, P256_G)
        self.credential_id = secrets.token_bytes(16)
        self.user_handle = None
        self.sign_count = 0

    # Signe ces octets en ECDSA P-256 avec SHA-256, au format DER qu'attend WebAuthn.
    def sign(self, data):
        digest = int.from_bytes(hashlib.sha256(data).digest(), "big")
        while True:
            nonce = secrets.randbelow(P256_N - 1) + 1
            r = p256_multiply(nonce, P256_G)[0] % P256_N
            s = pow(nonce, -1, P256_N) * (digest + r * self.private_key) % P256_N
            if r and s:
                body = der_integer(r) + der_integer(s)
                return b"\x30" + bytes([len(body)]) + body

    # Donne le contexte du navigateur (clientDataJSON) pour cette cérémonie et ce défi de Keycloak.
    @staticmethod
    def client_data(ceremony, challenge):
        origin = urllib.parse.urlsplit(KEYCLOAK)
        return json.dumps({"type": ceremony, "challenge": challenge, "origin": f"{origin.scheme}://{origin.netloc}",
                           "crossOrigin": False}).encode()

    # Répond à la page de création d'une passkey : les champs du formulaire « register ».
    def create(self, page):
        challenge, rp_id = webauthn_value(page, "challenge"), webauthn_value(page, "rpId")
        self.user_handle = from_base64url(webauthn_value(page, "userid"))
        cose_key = {1: 2, 3: -7, -1: 1, -2: self.public_point[0].to_bytes(32, "big"), -3: self.public_point[1].to_bytes(32, "big")}
        # Drapeaux : utilisateur présent (UP), utilisateur vérifié (UV), clé jointe (AT).
        authenticator_data = (hashlib.sha256(rp_id.encode()).digest() + bytes([0x45]) + (0).to_bytes(4, "big") + bytes(16)
                              + len(self.credential_id).to_bytes(2, "big") + self.credential_id + cbor(cose_key))
        return {"clientDataJSON": base64url(self.client_data("webauthn.create", challenge)),
                "attestationObject": base64url(cbor({"fmt": "none", "attStmt": {}, "authData": authenticator_data})),
                "publicKeyCredentialId": base64url(self.credential_id), "authenticatorLabel": "Téléphone d'essai",
                "transports": "internal", "authenticatorAttachment": "platform", "error": ""}

    # Répond à la page de connexion par passkey : les champs du formulaire « webauth », signés avec la clé de l'appareil.
    def authenticate(self, page):
        challenge, rp_id = webauthn_value(page, "challenge"), webauthn_value(page, "rpId")
        self.sign_count += 1
        authenticator_data = hashlib.sha256(rp_id.encode()).digest() + bytes([0x05]) + self.sign_count.to_bytes(4, "big")
        client_data = self.client_data("webauthn.get", challenge)
        signature = self.sign(authenticator_data + hashlib.sha256(client_data).digest())
        return {"clientDataJSON": base64url(client_data), "authenticatorData": base64url(authenticator_data),
                "signature": base64url(signature), "credentialId": base64url(self.credential_id),
                "userHandle": base64url(self.user_handle), "error": ""}


# Appelle l'API d'administration de Keycloak avec le compte administrateur temporaire.
class Admin:
    def __init__(self):
        self.password = os.environ.get("KEYCLOAK_ADMIN_PASSWORD")
        if not self.password:
            sys.exit("Donne KEYCLOAK_ADMIN_PASSWORD (le mot de passe de l'administrateur temporaire de Keycloak).")
        self.sign_in()

    # Demande un jeton d'administrateur, valable une minute : call le redemande dès qu'il a expiré.
    def sign_in(self):
        status, answer = post_json(f"{KEYCLOAK}/realms/master/protocol/openid-connect/token",
                                   {"grant_type": "password", "client_id": "admin-cli", "username": "admin", "password": self.password})
        if status != 200:
            sys.exit(f"Connexion de l'administrateur refusée ({status}).")
        self.token = answer["access_token"]

    # Envoie une requête JSON à l'API d'administration et renvoie le code HTTP et la réponse lue, avec un jeton neuf si
    # l'ancien a expiré.
    def call(self, method, path, body=None):
        status, answer = self.send(method, path, body)
        if status == 401:
            self.sign_in()
            status, answer = self.send(method, path, body)
        return status, answer

    # Envoie une requête JSON à l'API d'administration, avec le jeton actuel.
    def send(self, method, path, body=None):
        data = json.dumps(body).encode() if body is not None else None
        request = urllib.request.Request(f"{KEYCLOAK}/admin/realms{path}", data=data, method=method,
                                         headers={"Authorization": "Bearer " + self.token, "Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(request, timeout=60) as raw:
                content = raw.read()
                return raw.status, json.loads(content) if content else None
        except urllib.error.HTTPError as error:
            content = error.read()
            try:
                return error.code, json.loads(content) if content else None
            except json.JSONDecodeError:
                return error.code, content.decode(errors="replace")[:300]

    # Renvoie l'utilisateur du realm qui a exactement cette adresse, ou None.
    def user(self, realm, email):
        _, users = self.call("GET", f"/{realm}/users?" + urllib.parse.urlencode({"email": email, "exact": "true"}))
        return users[0] if users else None

    # Renvoie l'état du blocage d'un utilisateur : nombre d'échecs, bloqué ou non.
    def lockout(self, realm, user_id):
        return self.call("GET", f"/{realm}/attack-detection/brute-force/users/{user_id}")[1]

    # Renvoie les moyens de connexion d'un utilisateur (mot de passe, OTP, codes de secours, passkeys).
    def credentials(self, realm, user_id):
        return self.call("GET", f"/{realm}/users/{user_id}/credentials")[1]

    # Renvoie les événements d'un utilisateur, du plus récent au plus ancien.
    def events(self, realm, user_id, event_type=None):
        query = {"user": user_id, "max": "500"}
        if event_type:
            query["type"] = event_type
        return self.call("GET", f"/{realm}/events?" + urllib.parse.urlencode(query))[1]


# Lit les e-mails que Mailpit a reçus pour une adresse, du plus récent au plus ancien.
def emails_to(address):
    query = urllib.parse.urlencode({"query": f'to:"{address}"'})
    with urllib.request.urlopen(f"{MAILPIT}/api/v1/search?{query}", timeout=30) as raw:
        messages = json.loads(raw.read())["messages"]
    result = []
    for message in messages:
        with urllib.request.urlopen(f"{MAILPIT}/api/v1/message/{message['ID']}", timeout=30) as raw:
            result.append(json.loads(raw.read()))
    return result


# Attend qu'un e-mail dont l'objet contient ce texte arrive pour cette adresse, et le renvoie (ou None après 20 secondes).
def wait_for_email(address, subject_part, already_seen=0):
    for _ in range(80):
        matching = [message for message in emails_to(address) if subject_part in message["Subject"]]
        if len(matching) > already_seen:
            return matching[0]
        time.sleep(0.25)
    return None


# Renvoie le premier lien de Keycloak d'un e-mail.
def link_in(message):
    found = re.search(re.escape(KEYCLOAK) + r"[^\s\"'<>]+", message["Text"])
    return html.unescape(found.group(0)) if found else None


# Vérifie qu'une page ou un e-mail n'a ni vouvoiement ni vocabulaire étranger aux GR.
def check_wording(text, where):
    found = sorted({match.group(0).lower() for match in FORBIDDEN_WORDS.finditer(text)})
    check(not found, f"{where} : texte tutoyé, avec les mots des GR" + (f" (trouvé : {', '.join(found)})" if found else ""))


# Crée une adresse jetable, propre à ce lancement.
def new_address(label):
    return f"essai-{label}-{secrets.token_hex(4)}@walletflow.localhost"


# Crée un mot de passe qui suit les règles : 12 à 128 caractères, majuscule, minuscule, chiffre, caractère spécial.
def new_password():
    return "Wf-" + secrets.token_hex(8) + "a9Z!"


# Ouvre la page de connexion de l'application et renvoie le navigateur, la page et le vérificateur PKCE.
def open_login(realm, extra=None):
    browser = Browser()
    verifier, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, extra))
    return browser, page, verifier


# Envoie le formulaire d'inscription : l'adresse seule, car Keycloak 26.8 fait choisir le mot de passe après la confirmation
# de l'adresse (option « always_set_password_on_register_form » laissée à faux). Renvoie le navigateur et la page.
def register(realm, address):
    browser = Browser()
    _, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, endpoint="registrations"))
    return browser, browser.submit(page, "kc-register-form", {"email": address})


# Ouvre le lien de confirmation dans un navigateur neuf, comme l'application e-mail d'un téléphone, et passe la page
# « confirme que l'adresse est la tienne ». Renvoie le navigateur et la page du choix du mot de passe.
def open_confirmation(link):
    browser = Browser()
    page = browser.request(link)
    if page.form("kc-passwd-update-form") is None and page.link("key="):
        page = browser.request(urllib.parse.urljoin(page.url, page.link("key=")))
    return browser, page


# Inscrit un utilisateur, confirme son adresse avec le lien de l'e-mail, y choisit son mot de passe, et le renvoie.
def register_confirmed(realm, address, password=None):
    password = password or new_password()
    register(realm, address)
    message = wait_for_email(address, "Confirme ton adresse")
    if message is None:
        raise AssertionError("Aucun e-mail de confirmation pour " + address)
    browser, page = open_confirmation(link_in(message))
    browser.submit(page, "kc-passwd-update-form", {"password-new": password, "password-confirm": password})
    return password


# Se connecte par le formulaire, avec un code de l'application si on en donne un. Renvoie le navigateur et la dernière page.
def log_in(realm, address, password, otp_secret=None):
    browser, page, verifier = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    if otp_secret is not None and page.form("kc-otp-login-form") is not None:
        page = browser.submit(page, "kc-otp-login-form", {"otp": unused_code(otp_secret)})
    return browser, page, verifier


# Active la double authentification d'un utilisateur déjà inscrit, et renvoie le secret et les codes de secours.
def enable_two_factor(realm, address, password):
    browser, page, verifier = open_login(realm, {"kc_action": "CONFIGURE_TOTP"})
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    form = page.form("kc-totp-settings-form")
    if form is None:
        raise AssertionError("Page d'activation de la double authentification absente : " + page.text[:300])
    secret = form["fields"]["totpSecret"]
    page = browser.submit(page, "kc-totp-settings-form", {"totp": unused_code(secret), "userLabel": "Téléphone d'essai"})
    codes_form = page.form("kc-recovery-codes-settings-form")
    codes = codes_form["fields"].get("generatedRecoveryAuthnCodes", "").split(",") if codes_form else []
    if codes_form is not None:
        page = browser.submit(page, "kc-recovery-codes-settings-form", {"kcRecoveryCodesConfirmationCheck": "on"})
    return secret, codes, browser, page


# Crée le realm d'essai : le même fichier, avec des durées de blocage courtes. Efface d'abord une copie oubliée.
def create_test_realm(admin):
    admin.call("DELETE", f"/{TEST_REALM}")
    realm = json.loads(REALM_FILE.read_text(encoding="utf-8"))
    realm["realm"] = TEST_REALM
    realm["displayName"] = "WalletFlow"
    realm["waitIncrementSeconds"] = TEST_WAIT_INCREMENT
    realm["maxFailureWaitSeconds"] = TEST_MAX_WAIT
    # Un identifiant de flux est unique sur tout le serveur : la copie reçoit des identifiants neufs, et ses clients les suivent.
    new_ids = {flow["id"]: str(uuid.uuid4()) for flow in realm["authenticationFlows"] if "id" in flow}
    for flow in realm["authenticationFlows"]:
        if "id" in flow:
            flow["id"] = new_ids[flow["id"]]
    for client in realm["clients"]:
        overrides = client.get("authenticationFlowBindingOverrides", {})
        for binding, flow_id in overrides.items():
            overrides[binding] = new_ids.get(flow_id, flow_id)
    status, answer = admin.call("POST", "", realm)
    if status != 201:
        sys.exit(f"Le realm d'essai n'a pas pu être créé ({status}) : {answer}")


# Vérifie les vraies valeurs du realm walletflow, telles que Keycloak les a importées (GR Auth, D4, D5, D10).
def check_real_realm(admin):
    section("Réglages du realm walletflow, relus dans Keycloak")
    status, realm = admin.call("GET", f"/{REAL_REALM}")
    check(status == 200, "le realm walletflow existe (importé au démarrage)")
    if status != 200:
        return
    expected = {
        "registrationAllowed": True, "registrationEmailAsUsername": True, "duplicateEmailsAllowed": False,
        "verifyEmail": True, "resetPasswordAllowed": True, "rememberMe": False, "editUsernameAllowed": False,
        "bruteForceProtected": True, "permanentLockout": False, "bruteForceStrategy": "LINEAR", "failureFactor": 5,
        "waitIncrementSeconds": 900, "maxFailureWaitSeconds": 86400, "quickLoginCheckMilliSeconds": 0,
        # Le compteur d'échecs repart aussi à zéro après un an sans nouvel échec (décision du 03/12/2026).
        "maxDeltaTimeSeconds": 31536000,
        "ssoSessionIdleTimeout": 1800, "ssoSessionMaxLifespan": 43200, "accessTokenLifespan": 300,
        "revokeRefreshToken": True, "refreshTokenMaxReuse": 0, "defaultLocale": "fr", "loginTheme": "walletflow",
        "emailTheme": "walletflow", "browserFlow": "walletflow-navigateur", "resetCredentialsFlow": "walletflow-recuperation",
        "webAuthnPolicyPasswordlessPasskeysEnabled": True, "otpPolicyDigits": 6, "otpPolicyPeriod": 30,
        "otpPolicyCodeReusable": False, "eventsEnabled": True, "adminEventsEnabled": True,
        # Les événements restent un an, même après l'effacement du compte (GR Suppression, décision du 04/12/2026).
        "eventsExpiration": 31536000,
    }
    for key, value in expected.items():
        check(realm.get(key) == value, f"{key} = {value!r} (lu : {realm.get(key)!r})")
    policy = realm.get("passwordPolicy", "")
    for part in ("length(12)", "upperCase(1)", "lowerCase(1)", "digits(1)", "specialChars(1)", "notEmail", "regexPattern(",
                 "maxAuthAge(0)", "passwordBlacklist(ncsc-100k.txt)"):
        check(part in policy, f"politique du mot de passe : {part}")
    attributes = realm.get("attributes", {})
    check(attributes.get("actionTokenGeneratedByUserLifespan.reset-credentials") == "1800",
          "lien de récupération : 30 minutes")
    check(attributes.get("actionTokenGeneratedByUserLifespan.verify-email") == "86400", "lien de confirmation : 24 heures")
    check(attributes.get("actionTokenGeneratedByUserLifespan.update-email") == "86400", "lien de changement d'adresse : 24 heures")
    check(attributes.get("adminEventsExpiration") == "31536000", "événements d'administration gardés un an")
    _, actions = admin.call("GET", f"/{REAL_REALM}/authentication/required-actions")
    by_alias = {action["alias"]: action for action in actions}
    check(by_alias.get("delete_account", {}).get("enabled") is False, "l'utilisateur ne peut pas supprimer son compte dans Keycloak")
    check(by_alias.get("UPDATE_EMAIL", {}).get("enabled") is True
          and by_alias.get("UPDATE_EMAIL", {}).get("config", {}).get("verifyEmail") == "true",
          "changement d'adresse ouvert, et la nouvelle adresse doit être confirmée par un lien (GR Compte)")
    check(by_alias.get("CONFIGURE_TOTP", {}).get("config", {}).get("add-recovery-codes") == "true",
          "l'activation de la double authentification enchaîne sur les codes de secours")
    check(by_alias.get("delete_credential", {}).get("enabled") is False,
          "delete_credential est coupé : passkeys et double authentification se retirent par l'API (décision du 04/12/2026)")
    for alias in ("CONFIGURE_TOTP", "CONFIGURE_RECOVERY_AUTHN_CODES", "webauthn-register-passwordless",
                  "UPDATE_PASSWORD", "UPDATE_EMAIL"):
        _, settings = admin.call("GET", f"/{REAL_REALM}/authentication/required-actions/{alias}/config")
        check(isinstance(settings, dict) and settings.get("config", {}).get("max_auth_age") == "0",
              f"{alias} : l'utilisateur confirme son identité à chaque fois (max_auth_age 0)")
    _, clients = admin.call("GET", f"/{REAL_REALM}/clients?clientId=account-console")
    check(bool(clients) and clients[0]["enabled"] is False, "la console du compte de Keycloak est coupée")
    _, all_clients = admin.call("GET", f"/{REAL_REALM}/clients")
    by_client = {client["clientId"]: client for client in all_clients}
    check(by_client.get("admin-cli", {}).get("enabled") is False, "admin-cli est coupé dans ce realm")
    direct = sorted(client["clientId"] for client in all_clients if client.get("enabled") and client.get("directAccessGrantsEnabled"))
    check(direct == ["walletflow-serveur"], f"seul walletflow-serveur accepte un mot de passe envoyé tel quel ({direct})")
    server = by_client.get("walletflow-serveur", {})
    _, flows = admin.call("GET", f"/{REAL_REALM}/authentication/flows")
    override = next((flow["alias"] for flow in flows if flow["id"] == server.get("authenticationFlowBindingOverrides", {}).get("direct_grant")), None)
    check(server.get("publicClient") is False and server.get("serviceAccountsEnabled") is True and override == "walletflow-verification-mot-de-passe",
          f"walletflow-serveur : confidentiel, compte de service, mot de passe seul par {override}")
    _, account = admin.call("GET", f"/{REAL_REALM}/clients/{server.get('id')}/service-account-user")
    _, mappings = admin.call("GET", f"/{REAL_REALM}/users/{account.get('id')}/role-mappings")
    roles = sorted(role["name"] for role in mappings.get("clientMappings", {}).get("realm-management", {}).get("mappings", []))
    check(roles == ["manage-users", "view-events", "view-users"],
          f"compte de service de l'API : view-users, manage-users et view-events seulement ({roles})")
    mobile = by_client.get("walletflow-mobile", {})
    check("kc-admin-api" not in mobile.get("defaultClientScopes", []) + mobile.get("optionalClientScopes", []),
          "les jetons de l'application ne visent jamais l'API d'administration de Keycloak")
    # Le rôle d'administrateur vit dans la base de WalletFlow, donné depuis le serveur (GR Admin) : un rôle du realm du même nom
    # ne servirait à rien, et laisserait croire qu'il protège quelque chose.
    _, realm_roles = admin.call("GET", f"/{REAL_REALM}/roles")
    _, mobile_roles = admin.call("GET", f"/{REAL_REALM}/clients/{mobile.get('id')}/scope-mappings/realm")
    check("administrateur" not in [role["name"] for role in realm_roles or []] and not mobile_roles,
          "aucun rôle d'administrateur chez Keycloak, et aucun rôle du realm dans les jetons de l'application")
    _, keys = admin.call("GET", f"/{REAL_REALM}/keys")
    algorithms = {key["algorithm"] for key in keys.get("keys", []) if key.get("status") == "ACTIVE"}
    check("RS256" in algorithms, "le realm a sa propre clé RS256, créée à l'import")


# Attaque les règles du client mobile : adresse de retour, PKCE, flux interdits, code rejoué, console du compte.
def check_client_rules(realm, admin):
    section("Client mobile : adresse de retour exacte, PKCE S256, aucun autre flux")
    verifier, challenge = pkce_pair()
    for redirect in ("https://attaquant.example/vol", "walletflow://auth/callback/../autre", "walletflow://auth/callbackx",
                     "walletflow://auth/callback?x=1", "walletflow://AUTH/callback", "http://localhost:8180/"):
        browser = Browser()
        page = browser.request(authorization_url(realm, challenge, {"redirect_uri": redirect}))
        check(browser.app_redirect is None and page.status == 400,
              f"adresse de retour {redirect} refusée sans redirection (HTTP {page.status})")

    cases = {
        "sans PKCE": {"code_challenge": None, "code_challenge_method": None},
        "PKCE plain": {"code_challenge": verifier, "code_challenge_method": "plain"},
        "flux implicite": {"response_type": "token"},
        "flux hybride": {"response_type": "code id_token", "nonce": "n"},
    }
    for label, extra in cases.items():
        browser = Browser()
        page = browser.request(authorization_url(realm, challenge, extra))
        refused = (browser.app_redirect is not None and "error=" in browser.app_redirect) or page.status >= 400
        check(refused and page.form("kc-form-login") is None, f"{label} : refusé avant la page de connexion")

    token_url = f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/token"
    status, answer = post_json(token_url, {"grant_type": "password", "client_id": CLIENT_ID, "username": "x@y.fr", "password": "x"})
    check(status in (400, 401) and answer.get("error") == "unauthorized_client", f"flux direct (mot de passe) refusé : {answer.get('error')}")
    status, answer = post_json(token_url, {"grant_type": "client_credentials", "client_id": CLIENT_ID})
    check(status in (400, 401) and answer.get("error") in ("unauthorized_client", "invalid_client"),
          f"flux client_credentials refusé : {answer.get('error')}")
    status, answer = post_json(token_url, {"grant_type": "password", "client_id": "admin-cli", "username": "x@y.fr", "password": "x"})
    check(status in (400, 401) and answer.get("error") in ("unauthorized_client", "invalid_client"),
          f"flux direct par admin-cli refusé : {answer.get('error')}")
    status, answer = post_json(token_url, {"grant_type": "password", "client_id": "walletflow-serveur", "username": "x@y.fr", "password": "x"})
    check(status in (400, 401) and answer.get("error") in ("unauthorized_client", "invalid_client"),
          f"flux direct par walletflow-serveur sans son secret refusé : {answer.get('error')}")

    address = new_address("client")
    password = register_confirmed(realm, address)
    browser, page, verifier = log_in(realm, address, password)
    check(browser.app_redirect is not None and "code=" in browser.app_redirect, "connexion : retour à l'application avec un code")
    status, answer = exchange_code(realm, browser.app_redirect, None)
    check(status == 400, f"code échangé sans vérificateur PKCE : refusé ({answer.get('error')})")
    browser, page, verifier = log_in(realm, address, password)
    status, tokens = exchange_code(realm, browser.app_redirect, "faux-" + verifier)
    check(status == 400, f"code échangé avec un mauvais vérificateur : refusé ({tokens.get('error')})")
    browser, page, verifier = log_in(realm, address, password)
    status, tokens = exchange_code(realm, browser.app_redirect, verifier)
    check(status == 200, "code échangé avec le bon vérificateur : jetons reçus")
    status_again, again = exchange_code(realm, browser.app_redirect, verifier)
    check(status_again == 400, f"même code rejoué : refusé ({again.get('error')})")
    if status == 200:
        access = jwt_payload(tokens["access_token"])
        audience = access.get("aud") if isinstance(access.get("aud"), list) else [access.get("aud")]
        check("walletflow-api" in audience, f"jeton d'accès destiné à walletflow-api (aud : {audience})")
        check(access.get("azp") == CLIENT_ID and access.get("typ") == "Bearer", "jeton d'accès : azp et typ attendus")
        check(access["exp"] - access["iat"] == 300, f"jeton d'accès valable 5 minutes ({access['exp'] - access['iat']} s)")
        leaked = [claim for claim in ("name", "given_name", "family_name", "preferred_username") if claim in access]
        check(not leaked, f"jeton d'accès sans nom ni prénom (trouvé : {leaked})")
        refresh = jwt_payload(tokens["refresh_token"])
        check(refresh.get("typ") == "Refresh", f"jeton de rafraîchissement en ligne, pas hors ligne ({refresh.get('typ')})")
    offline_browser = Browser()
    offline_verifier, offline_challenge = pkce_pair()
    page = offline_browser.request(authorization_url(realm, offline_challenge, {"scope": "openid offline_access"}))
    if page.form("kc-form-login") is not None:
        page = offline_browser.submit(page, "kc-form-login", {"username": address, "password": password})
    if offline_browser.app_redirect and "code=" in offline_browser.app_redirect:
        _, offline_tokens = exchange_code(realm, offline_browser.app_redirect, offline_verifier)
        offline_type = jwt_payload(offline_tokens["refresh_token"]).get("typ") if "refresh_token" in offline_tokens else None
        check(offline_type != "Offline", f"portée offline_access demandée : pas de jeton hors ligne ({offline_type})")
    else:
        check(offline_browser.app_redirect is not None and "error=invalid_scope" in offline_browser.app_redirect,
              "portée offline_access demandée : refusée avant la page de connexion (invalid_scope)")

    page = Browser().request(f"{KEYCLOAK}/realms/{realm}/account/")
    check(page.status >= 400 or "account" not in page.url or page.form("kc-form-login") is None,
          f"console du compte de Keycloak inaccessible (HTTP {page.status})")


# Attaque l'inscription : adresse seule au formulaire, adresse déjà prise, confirmation, renvoi du lien, règles du mot de
# passe (choisi après la confirmation), textes.
def check_registration(realm, admin):
    section("Inscription et confirmation de l'adresse (GR Auth)")
    browser = Browser()
    _, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, endpoint="registrations"))
    check_wording(page.text, "page d'inscription")
    form = page.form("kc-register-form")
    check(form is not None and "password" not in form["fields"],
          "le formulaire d'inscription demande l'adresse seule : le mot de passe se choisit après la confirmation")

    address = new_address("inscription")
    browser, waiting_page = register(realm, address)
    check("Un e-mail pour confirmer ton adresse a été envoyé" in waiting_page.text,
          "après l'inscription : invitation à confirmer l'adresse")
    check_wording(waiting_page.text, "page « confirme ton adresse »")
    check(browser.app_redirect is None, "pas de connexion avant la confirmation")
    message = wait_for_email(address, "Confirme ton adresse e-mail WalletFlow")
    check(message is not None, "e-mail de confirmation reçu")
    if message is None:
        return
    check_wording(message["Text"] + " " + message["HTML"], "e-mail de confirmation")
    link = link_in(message)
    token = urllib.parse.parse_qs(urllib.parse.urlparse(link).query).get("key", [""])[0]
    payload = jwt_payload(token)
    check(payload["exp"] - payload["iat"] == 86400, f"lien de confirmation valable 24 heures ({payload['exp'] - payload['iat']} s)")

    _, page = register(realm, address)
    check("Cette adresse e-mail est déjà utilisée." in page.text, "deuxième inscription, adresse non confirmée : « déjà utilisée » (D2)")
    wrong = Browser()
    _, challenge = pkce_pair()
    page = wrong.request(authorization_url(realm, challenge))
    page = wrong.submit(page, "kc-form-login", {"username": address, "password": new_password()})
    check("Identifiants incorrects." in page.text and wrong.app_redirect is None,
          "adresse non confirmée, donc encore sans mot de passe : « Identifiants incorrects. »")
    page = browser.request(urllib.parse.urljoin(waiting_page.url, waiting_page.link("login-actions")))
    time.sleep(1)
    # Keycloak donne les secondes qui restent à attendre : 30 au plus, moins le temps écoulé depuis le premier e-mail.
    remaining = re.search(r"Attends (\d+) secondes", page.text)
    check(remaining is not None and 1 <= int(remaining.group(1)) <= 30 and len(emails_to(address)) == 1,
          "renvoi du lien tout de suite : refusé, avec le délai à attendre"
          + (f" ({remaining.group(1)} s)" if remaining else ""))
    time.sleep(30)
    page = browser.request(urllib.parse.urljoin(page.url, page.link("login-actions")))
    second = wait_for_email(address, "Confirme ton adresse e-mail WalletFlow", already_seen=1)
    check(second is not None, "renvoi du lien 30 secondes plus tard : nouvel e-mail")

    confirming = Browser()
    page = confirming.request(link)
    check_wording(page.text, "page « confirme que l'adresse est la tienne »")
    check(admin.user(realm, address).get("emailVerified") is False, "ouvrir le lien ne confirme rien avant le clic")
    if page.form("kc-passwd-update-form") is None and page.link("key="):
        page = confirming.request(urllib.parse.urljoin(page.url, page.link("key=")))
    print(f"  constat : adresse confirmée avant le choix du mot de passe = {admin.user(realm, address).get('emailVerified')}")
    check(page.form("kc-passwd-update-form") is not None, "le lien mène au choix du mot de passe")
    check_wording(page.text, "page du choix du mot de passe")
    user_id = admin.user(realm, address)["id"]
    weak_passwords = {
        "Court-1a": "au moins 12 caractères",
        "sans-majuscule-12": "au moins une majuscule",
        "SANS-MINUSCULE-12": "au moins une minuscule",
        "Sans-Chiffre-Ici": "au moins un chiffre",
        "SansSpecial12345": "au moins un caractère spécial",
        "Aa1!" + "x" * 125: "de 12 à 128 caractères",
        "Walletflow-12​ab": "sans caractère invisible",
        "Walletflow-12‮ab": "sans caractère invisible",
        # Un mot de passe de la liste du NCSC qui passe toutes les autres règles, écrit avec d'autres majuscules.
        "G00dpA$$W0rd": "trop courant",
    }
    for password, expected in weak_passwords.items():
        page = confirming.submit(page, "kc-passwd-update-form", {"password-new": password, "password-confirm": password})
        types = {credential["type"] for credential in admin.credentials(realm, user_id)}
        check(expected in page.text and "password" not in types, f"mot de passe refusé ({len(password)} car.) : « {expected} »")
    password = new_password()
    page = confirming.submit(page, "kc-passwd-update-form", {"password-new": password, "password-confirm": password + "x"})
    types = {credential["type"] for credential in admin.credentials(realm, user_id)}
    check(page.form("kc-passwd-update-form") is not None and "password" not in types, "confirmation différente : refusée")
    page = confirming.submit(page, "kc-passwd-update-form", {"password-new": password, "password-confirm": password})
    confirmed = admin.user(realm, address)
    check(confirmed.get("emailVerified") is True and not confirmed.get("requiredActions"), "adresse confirmée et mot de passe choisi")
    alert = wait_for_email(address, "Mot de passe enregistré pour ton compte WalletFlow")
    check(alert is not None and "à l'inscription ou en changeant ton mot de passe" in alert["Text"],
          "mot de passe choisi à l'inscription : l'alerte « mot de passe enregistré » vaut aussi pour ce cas")
    if alert is not None:
        check_wording(alert["Text"] + " " + alert["HTML"], "e-mail « mot de passe enregistré »")
        check(re.search(r"le \d\d/\d\d/\d{4} à \d{1,2} h \d\d \(heure de Paris\)", alert["Text"]) is not None,
              "date de l'alerte au format « le 01/12/2026 à 9 h 05 (heure de Paris) »")
    check_wording(page.text, "page après le choix du mot de passe")
    page = Browser().request(link)
    check("déjà confirmée" in page.text or "n'est plus valide" in page.text or "a expiré" in page.text,
          f"lien de confirmation rouvert : sans effet (« {page.text[:120]} »)")
    check_wording(page.text, "page du lien rouvert")

    same_as_email = "A.b1-" + secrets.token_hex(3) + "@walletflow.localhost"
    register(realm, same_as_email)
    message = wait_for_email(same_as_email.lower(), "Confirme ton adresse")
    if message is not None:
        other, page = open_confirmation(link_in(message))
        page = other.submit(page, "kc-passwd-update-form", {"password-new": same_as_email, "password-confirm": same_as_email})
        check("ne doit pas être ton adresse e-mail" in page.text, "mot de passe identique à l'adresse : refusé")
    else:
        check(False, "e-mail de confirmation reçu pour l'adresse en majuscules")

    emoji_address = new_address("emoji")
    emoji_password = "Aa1!" + "\U0001F600" * 8
    register_confirmed(realm, emoji_address, emoji_password)
    types = {credential["type"] for credential in admin.credentials(realm, admin.user(realm, emoji_address)["id"])}
    check("password" in types, "12 caractères dont 8 emoji : accepté, comme par l'API")

    unknown = Browser()
    _, challenge = pkce_pair()
    page = unknown.request(authorization_url(realm, challenge))
    unknown_page = unknown.submit(page, "kc-form-login", {"username": new_address("inconnu"), "password": password})
    known = Browser()
    _, challenge = pkce_pair()
    page = known.request(authorization_url(realm, challenge))
    known_page = known.submit(page, "kc-form-login", {"username": address, "password": password + "x"})
    check("Identifiants incorrects." in unknown_page.text and "Identifiants incorrects." in known_page.text,
          "adresse inconnue et mauvais mot de passe : même message « Identifiants incorrects. »")
    check_wording(known_page.text, "page de connexion en erreur")
    signed_in, page, verifier = log_in(realm, address, password)
    check(signed_in.app_redirect is not None and "code=" in signed_in.app_redirect, "adresse confirmée : connexion réussie")

    abandoned = new_address("abandon")
    register(realm, abandoned)
    message = wait_for_email(abandoned, "Confirme ton adresse")
    if message is not None:
        open_confirmation(link_in(message))
        user = admin.user(realm, abandoned)
        print(f"  constat lien ouvert puis mot de passe jamais choisi : adresse confirmée = {user.get('emailVerified')}, "
              f"actions en attente = {user.get('requiredActions')}")


# Demande un lien « mot de passe oublié » pour cette adresse, et renvoie la page affichée ensuite.
def request_reset(realm, address):
    browser, page, _ = open_login(realm)
    reset_link = page.link("reset-credentials")
    if reset_link is None:
        raise AssertionError("Lien « Mot de passe oublié » absent de la page de connexion")
    page = browser.request(urllib.parse.urljoin(page.url, reset_link))
    check_wording(page.text, "page « mot de passe oublié »")
    return browser.submit(page, "kc-reset-password-form", {"username": address})


# Ouvre le lien de récupération dans un navigateur neuf et choisit ce mot de passe. Renvoie le navigateur et la page.
def complete_reset(link, new_password_value):
    browser = Browser()
    page = browser.request(link)
    if page.form("kc-passwd-update-form") is None and page.link("key="):
        page = browser.request(urllib.parse.urljoin(page.url, page.link("key=")))
    page = browser.submit(page, "kc-passwd-update-form", {"password-new": new_password_value, "password-confirm": new_password_value})
    return browser, page


# Attaque la récupération du mot de passe : même message, lien de 30 minutes à usage unique, reconnexion, 2FA gardée.
def check_password_reset(realm, admin):
    section("Mot de passe oublié (GR Auth)")
    address = new_address("oubli")
    password = register_confirmed(realm, address)
    known_page = request_reset(realm, address)
    unknown_page = request_reset(realm, new_address("oubli-inconnu"))
    check(known_page.text == unknown_page.text, "adresse connue ou inconnue : exactement la même page")
    check("Si cette adresse correspond à un compte" in known_page.text, "message neutre affiché")
    message = wait_for_email(address, "Choisis un nouveau mot de passe WalletFlow")
    check(message is not None, "e-mail de récupération reçu")
    if message is None:
        return
    check_wording(message["Text"] + " " + message["HTML"], "e-mail de récupération")
    check(password not in message["Text"], "l'e-mail ne contient pas le mot de passe")
    link = link_in(message)
    key = urllib.parse.parse_qs(urllib.parse.urlparse(link).query).get("key", [""])[0]
    payload = jwt_payload(key)
    check(payload["exp"] - payload["iat"] == 1800, f"lien de récupération valable 30 minutes ({payload['exp'] - payload['iat']} s)")

    secret, codes, _, _ = enable_two_factor(realm, address, password)
    other_device, _, verifier = log_in(realm, address, password, otp_secret=secret)
    other_tokens = exchange_code(realm, other_device.app_redirect, verifier)[1]
    new_value = new_password()
    browser, page = complete_reset(link, new_value)
    check(browser.app_redirect is None, "après la récupération : pas de connexion directe (reconnexion forcée)")
    status, answer = post_json(f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/token",
                               {"grant_type": "refresh_token", "client_id": CLIENT_ID, "refresh_token": other_tokens["refresh_token"]})
    check(status == 400, f"après la récupération : l'autre appareil est déconnecté, sans case à cocher (GR Compte) ({answer.get('error')})")
    check(wait_for_email(address, "Mot de passe enregistré pour ton compte WalletFlow", already_seen=1) is not None,
          "après la récupération : alerte « mot de passe enregistré » (D7)")
    check_wording(page.text, "page après la récupération")
    page = Browser().request(link)
    check(page.form("kc-passwd-update-form") is None, "lien de récupération rouvert : refusé (usage unique)")
    user = admin.user(realm, address)
    types = {credential["type"] for credential in admin.credentials(realm, user["id"])}
    check("otp" in types, f"la récupération garde la double authentification ({sorted(types)})")
    browser, page, _ = log_in(realm, address, password)
    check(browser.app_redirect is None, "l'ancien mot de passe ne marche plus")
    browser, page, _ = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": new_value})
    check(page.form("kc-otp-login-form") is not None, "le nouveau mot de passe demande encore le code de l'application")

    unconfirmed = new_address("oubli-non-confirme")
    register(realm, unconfirmed)
    wait_for_email(unconfirmed, "Confirme ton adresse")
    request_reset(realm, unconfirmed)
    reset_message = wait_for_email(unconfirmed, "Choisis un nouveau mot de passe WalletFlow")
    check(reset_message is not None, "adresse non confirmée : l'e-mail de récupération part quand même")
    if reset_message is None:
        return
    page = Browser().request(link_in(reset_message))
    check(page.form("kc-passwd-update-form") is None and "Confirme ton adresse e-mail" in page.text
          and admin.user(realm, unconfirmed).get("emailVerified") is False,
          "adresse non confirmée : le lien de récupération demande d'abord de la confirmer")
    confirmation = wait_for_email(unconfirmed, "Confirme ton adresse", already_seen=1)
    check(confirmation is not None, "adresse non confirmée : la récupération renvoie le lien de confirmation")
    if confirmation is not None:
        finishing, page = open_confirmation(link_in(confirmation))
        chosen = new_password()
        finishing.submit(page, "kc-passwd-update-form", {"password-new": chosen, "password-confirm": chosen})
        user = admin.user(realm, unconfirmed)
        check(user.get("emailVerified") is True and not user.get("requiredActions"),
              "adresse non confirmée : le lien de confirmation termine l'inscription, mot de passe compris")


# Saisit un mauvais mot de passe pour cette adresse.
def fail_login(realm, address):
    browser, page, _ = open_login(realm)
    return browser.submit(page, "kc-form-login", {"username": address, "password": "Mauvais-Mot-2-Passe!"})


# Attend que le blocage de cet utilisateur soit levé, en lisant son état (au plus 40 secondes).
def wait_until_unlocked(admin, realm, user_id):
    for _ in range(160):
        if not admin.lockout(realm, user_id).get("disabled"):
            return True
        time.sleep(0.25)
    return False


# Lit la durée du blocage en cours dans Keycloak : de son dernier échec à la fin du blocage, en secondes (à une seconde près,
# Keycloak arrondissant la fin à la seconde).
def lock_duration(admin, realm, user_id):
    state = admin.lockout(realm, user_id)
    return state.get("failedLoginNotBefore", 0) - state.get("lastFailure", 0) / 1000


# Attaque le blocage : 5 tentatives, paliers de durée, plafond, bon mot de passe refusé, code compté, remise à zéro, course.
def check_lockout(realm, admin):
    section(f"Blocage, sur le realm d'essai (palier {TEST_WAIT_INCREMENT} s, plafond {TEST_MAX_WAIT} s, au lieu de 15 min et 24 h)")
    address = new_address("blocage")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    for attempt in range(4):
        fail_login(realm, address)
    time.sleep(0.5)
    state = admin.lockout(realm, user_id)
    check(state.get("numFailures") == 4 and not state.get("disabled"), f"4 échecs : pas encore bloqué ({state})")
    fail_login(realm, address)
    time.sleep(0.5)
    state = admin.lockout(realm, user_id)
    check(state.get("disabled") is True, "5e échec : compte bloqué")
    browser, page, _ = log_in(realm, address, password)
    check(browser.app_redirect is None and "Identifiants incorrects." in page.text,
          "pendant le blocage, le bon mot de passe est refusé, avec le message habituel")
    fail_login(realm, address)
    time.sleep(0.5)
    check(admin.lockout(realm, user_id).get("numFailures") == 5, "un essai pendant le blocage ne compte pas")
    first = lock_duration(admin, realm, user_id)
    check(abs(first - TEST_WAIT_INCREMENT) <= 1, f"1er blocage : {TEST_WAIT_INCREMENT} s (lu : {first:.1f} s)")
    wait_until_unlocked(admin, realm, user_id)
    fail_login(realm, address)
    time.sleep(0.5)
    second = lock_duration(admin, realm, user_id)
    check(abs(second - 2 * TEST_WAIT_INCREMENT) <= 1, f"2e blocage : un palier de plus, {2 * TEST_WAIT_INCREMENT} s (lu : {second:.1f} s)")
    wait_until_unlocked(admin, realm, user_id)
    fail_login(realm, address)
    time.sleep(0.5)
    third = lock_duration(admin, realm, user_id)
    check(abs(third - TEST_MAX_WAIT) <= 1, f"3e blocage : plafonné à {TEST_MAX_WAIT} s (lu : {third:.1f} s)")
    wait_until_unlocked(admin, realm, user_id)
    lock_emails = [message for message in emails_to(address) if "est bloqué" in message["Subject"]]
    check(len(lock_emails) == 3, f"un e-mail « compte bloqué » par blocage ({len(lock_emails)} reçus)")
    if lock_emails:
        check_wording(lock_emails[0]["Text"] + " " + lock_emails[0]["HTML"], "e-mail « compte bloqué »")
    others = [message["Subject"] for message in emails_to(address) if "est bloqué" not in message["Subject"]
              and "Confirme" not in message["Subject"] and "Mot de passe enregistré" not in message["Subject"]]
    check(not others, f"aucun e-mail à chaque échec de connexion ({others})")
    browser, page, _ = log_in(realm, address, password)
    check(browser.app_redirect is not None, "après le blocage, le bon mot de passe passe")
    time.sleep(0.5)
    check(admin.lockout(realm, user_id).get("numFailures") == 0, "une connexion réussie remet le compteur à zéro")

    section("Blocage : les mauvais codes de double authentification comptent")
    address = new_address("blocage-code")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    secret, codes, _, _ = enable_two_factor(realm, address, password)
    for attempt in range(5):
        browser, page, _ = open_login(realm)
        page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
        if page.form("kc-otp-login-form") is not None:
            page = browser.submit(page, "kc-otp-login-form", {"otp": "000000"})
    time.sleep(0.5)
    check(admin.lockout(realm, user_id).get("disabled") is True, "bon mot de passe et 5 mauvais codes : compte bloqué")
    browser, page, _ = log_in(realm, address, password, secret)
    check(browser.app_redirect is None, "pendant le blocage, le bon mot de passe et le bon code sont refusés")
    wait_until_unlocked(admin, realm, user_id)

    section("Blocage : récupération du mot de passe pendant un blocage")
    address = new_address("blocage-oubli")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    for attempt in range(5):
        fail_login(realm, address)
    time.sleep(0.5)
    request_reset(realm, address)
    message = wait_for_email(address, "Choisis un nouveau mot de passe WalletFlow")
    new_value = new_password()
    complete_reset(link_in(message), new_value)
    time.sleep(0.5)
    state = admin.lockout(realm, user_id)
    browser, page, _ = log_in(realm, address, new_value)
    print(f"  constat récupération pendant un blocage : compte {'encore bloqué' if browser.app_redirect is None else 'débloqué'}"
          f" ({state})")

    section("Blocage : essais en parallèle (course)")
    address = new_address("course")
    register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    prepared = []
    for attempt in range(30):
        browser, page, _ = open_login(realm)
        prepared.append((browser, page))
    with concurrent.futures.ThreadPoolExecutor(max_workers=30) as pool:
        list(pool.map(lambda item: item[0].submit(item[1], "kc-form-login",
                                                  {"username": address, "password": "Mauvais-Mot-2-Passe!"}), prepared))
    time.sleep(2)
    evaluated = [event for event in admin.events(realm, user_id, "LOGIN_ERROR") if event.get("error") == "invalid_user_credentials"]
    print(f"  constat course : 30 essais simultanés, {len(evaluated)} mots de passe réellement vérifiés avant le blocage")
    check(len(evaluated) <= 10, f"la course ne donne pas plus de 10 essais ({len(evaluated)})")


# Passe de la page du code à celle d'un code de secours (« Essayer une autre méthode »).
def choose_recovery_code(browser, page):
    page = browser.submit(page, "kc-select-try-another-way-form")
    options = [form for form in page.reader.forms if form["id"] == "kc-select-credential-form"]
    if not options:
        raise AssertionError("Choix de la méthode absent : " + page.text[:300])
    check_wording(page.text, "page « choisis une méthode de connexion »")
    chosen = next((form for form in options if "Code de secours" in " ".join(form["label"])), None)
    if chosen is None:
        raise AssertionError("Option « code de secours » absente : " + page.text[:300])
    return browser.send(page, chosen)


# Attaque la double authentification : activation, 12 codes, codes dans l'ordre et à usage unique, réauthentification,
# désactivation et réactivation.
def check_two_factor(realm, admin):
    section("Double authentification et codes de secours (GR Auth, D4)")
    address = new_address("double")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    secret, codes, _, last_page = enable_two_factor(realm, address, password)
    check(len(codes) == 12 and len(set(codes)) == 12, f"activation : 12 codes de secours différents ({len(codes)})")
    types = sorted(credential["type"] for credential in admin.credentials(realm, user_id))
    check(types == ["otp", "password", "recovery-authn-codes"], f"moyens de connexion du compte : {types}")

    browser, page, verifier = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    check(page.form("kc-otp-login-form") is not None, "le mot de passe ne suffit plus : le code est demandé")
    check_wording(page.text, "page du code")
    page = browser.submit(page, "kc-otp-login-form", {"otp": "123456" if totp_code(secret) != "123456" else "654321"})
    check("Code incorrect." in page.text and browser.app_redirect is None, "mauvais code : « Code incorrect. »")
    code = unused_code(secret)
    page = browser.submit(page, "kc-otp-login-form", {"otp": code})
    check(browser.app_redirect is not None, "bon code : connexion réussie")
    browser, page, _ = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    page = browser.submit(page, "kc-otp-login-form", {"otp": code})
    check(browser.app_redirect is None, "le même code ne sert pas deux fois")

    browser, page, _ = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    page = choose_recovery_code(browser, page)
    check_wording(page.text, "page du code de secours")
    asked = re.search(r"n° (\d+)", page.text)
    check(asked is not None and asked.group(1) == "1", f"le premier code de secours demandé est le n° 1 ({page.text[:80]})")
    page = browser.submit(page, "kc-recovery-code-login-form", {"recoveryCodeInput": codes[0]})
    check(browser.app_redirect is not None, "connexion avec le code de secours n° 1")
    events = admin.events(realm, user_id, "LOGIN")
    details = events[0].get("details", {}) if events else {}
    print(f"  constat code de secours : l'événement LOGIN porte {sorted(details)} (pour l'alerte « code de secours », D7)")
    browser, page, _ = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    page = choose_recovery_code(browser, page)
    asked = re.search(r"n° (\d+)", page.text)
    check(asked is not None and asked.group(1) == "2", "ensuite, c'est le n° 2 qui est demandé")
    page = browser.submit(page, "kc-recovery-code-login-form", {"recoveryCodeInput": codes[0]})
    check(browser.app_redirect is None, "le code n° 1 déjà servi est refusé")

    section("Réauthentification avant de toucher à la double authentification")
    browser, page, _ = log_in(realm, address, password, secret)
    # Keycloak compte l'âge de la connexion en secondes entières : dans la seconde même de la connexion, rien n'est redemandé.
    time.sleep(2)
    verifier, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, {"kc_action": "CONFIGURE_TOTP"}))
    check(page.form("kc-totp-settings-form") is None and page.form("kc-form-login") is not None,
          "session ouverte : réactiver demande d'abord de confirmer son identité")

    # Keycloak seul retirait l'application en laissant les codes de secours, qui continuaient d'être demandés à la connexion :
    # delete_credential est coupé, et l'API retire les deux (décision du 04/12/2026).
    otp_id = next(credential["id"] for credential in admin.credentials(realm, user_id) if credential["type"] == "otp")
    browser, page, _ = log_in(realm, address, password, secret)
    check(browser.app_redirect is not None, "connexion avec le code, juste avant l'essai de retrait")
    time.sleep(2)
    verifier, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, {"kc_action": f"delete_credential:{otp_id}"}))
    if page.form("kc-form-login") is not None:
        page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    if page.form("kc-otp-login-form") is not None:
        page = browser.submit(page, "kc-otp-login-form", {"otp": unused_code(secret)})
    confirm = next((form for form in page.reader.forms if any(name == "accept" for name, _ in form["buttons"])), None)
    if confirm is not None:
        page = browser.send(page, confirm, button=("accept", ""))
    types = sorted(credential["type"] for credential in admin.credentials(realm, user_id))
    check(types == ["otp", "password", "recovery-authn-codes"],
          f"kc_action=delete_credential ne retire plus l'application : rien ne part ({types})")
    print(f"  constat delete_credential coupé : {'retour vers l application' if browser.app_redirect else page.text[:100]}")

    # Ce que fait l'API (KeycloakAdministrationClient.RemoveTwoFactorAsync) : l'application et les codes, chacun par son identifiant.
    for credential in admin.credentials(realm, user_id):
        if credential["type"] in ("otp", "recovery-authn-codes"):
            admin.call("DELETE", f"/{realm}/users/{user_id}/credentials/{credential['id']}")
    types = sorted(credential["type"] for credential in admin.credentials(realm, user_id))
    check(types == ["password"], f"retrait par l'API : l'application et les codes de secours partent ensemble ({types})")
    browser, page, _ = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    check(browser.app_redirect is not None, "après le retrait, le mot de passe seul suffit : aucun code de secours n'est demandé")

    secret2, codes2, _, _ = enable_two_factor(realm, address, password)
    check(len(codes2) == 12 and not set(codes2) & set(codes), "réactivation : 12 nouveaux codes de secours")

    section("Lien du support : le mot de passe seul, vérifié par le client de l'API")
    _, servers = admin.call("GET", f"/{realm}/clients?clientId=walletflow-serveur")
    server_secret = admin.call("GET", f"/{realm}/clients/{servers[0]['id']}/client-secret")[1]["value"]
    token_url = f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/token"
    status, answer = post_json(token_url, {"grant_type": "password", "client_id": "walletflow-serveur", "client_secret": server_secret,
                                           "username": address, "password": password})
    check(status == 200, "bon mot de passe d'un compte avec double authentification : accepté sans code")
    if status == 200:
        post_json(f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/logout",
                  {"client_id": "walletflow-serveur", "client_secret": server_secret, "refresh_token": answer["refresh_token"]})
        check("walletflow-api" not in str(jwt_payload(answer["access_token"]).get("aud")), "ce jeton ne vise jamais l'API WalletFlow")
    before = admin.lockout(realm, user_id).get("numFailures", 0)
    status, answer = post_json(token_url, {"grant_type": "password", "client_id": "walletflow-serveur", "client_secret": server_secret,
                                           "username": address, "password": password + "x"})
    time.sleep(0.5)
    check(status == 400 and admin.lockout(realm, user_id).get("numFailures", 0) == before + 1,
          "mauvais mot de passe : refusé, et compté pour le blocage")


# Enregistre une passkey simulée pour cet utilisateur, comme depuis l'application : connexion, avec le code si la double
# authentification est activée, puis la page de création de passkey. Renvoie la passkey, le navigateur et la dernière page.
def add_passkey(realm, address, password, otp_secret=None):
    browser, page, _ = open_login(realm, {"kc_action": "webauthn-register-passwordless"})
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    if otp_secret is not None and page.form("kc-otp-login-form") is not None:
        page = browser.submit(page, "kc-otp-login-form", {"otp": unused_code(otp_secret)})
    if page.form("register") is None:
        raise AssertionError("Page de création de passkey absente : " + page.text[:300])
    passkey = SoftPasskey()
    page = browser.submit(page, "register", passkey.create(page))
    return passkey, browser, page


# Se connecte par passkey depuis la page de connexion de l'application, sans nom d'utilisateur. Avec forge, la signature est
# abîmée. Renvoie le navigateur, la dernière page et le vérificateur PKCE.
def log_in_with_passkey(realm, passkey, forge=False):
    browser, page, verifier = open_login(realm)
    answer = passkey.authenticate(page)
    if forge:
        signature = bytearray(from_base64url(answer["signature"]))
        signature[-1] ^= 0x01
        answer["signature"] = base64url(bytes(signature))
    page = browser.submit(page, "webauth", answer)
    return browser, page, verifier


# Attaque les passkeys (GR Auth, D6) avec une passkey simulée : création après une confirmation d'identité, connexion sans nom
# d'utilisateur ni code de l'application, signature forgée, compteur de blocage gardé, et passkey acceptée pendant un blocage.
def check_passkeys(realm, admin):
    section("Passkeys, avec une passkey simulée (GR Auth, D6)")
    address = new_address("passkey")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    secret, _, _, _ = enable_two_factor(realm, address, password)
    passkey, browser, _ = add_passkey(realm, address, password, secret)
    types = sorted(credential["type"] for credential in admin.credentials(realm, user_id))
    check("webauthn-passwordless" in types and browser.app_redirect is not None,
          f"passkey créée après une connexion avec mot de passe et code ({types})")

    browser, page, verifier = log_in_with_passkey(realm, passkey)
    check(browser.app_redirect is not None and page.form("kc-otp-login-form") is None,
          "connexion par passkey : sans nom d'utilisateur, et sans code malgré la double authentification (D6)")
    status, tokens = exchange_code(realm, browser.app_redirect, verifier) if browser.app_redirect else (0, {})
    has_login_time = status == 200 and "auth_time" in jwt_payload(tokens["access_token"])
    check(has_login_time, "jetons donnés à l'application, avec auth_time")

    before = admin.lockout(realm, user_id).get("numFailures", 0)
    browser, page, _ = log_in_with_passkey(realm, passkey, forge=True)
    time.sleep(0.5)
    after = admin.lockout(realm, user_id).get("numFailures", 0)
    check(browser.app_redirect is None, f"signature forgée : refusée (échecs comptés : {before} → {after})")

    log_in(realm, address, password, secret)
    for attempt in range(4):
        fail_login(realm, address)
    time.sleep(0.5)
    failures = admin.lockout(realm, user_id).get("numFailures", 0)
    browser, page, _ = log_in_with_passkey(realm, passkey)
    time.sleep(0.5)
    remaining = admin.lockout(realm, user_id).get("numFailures", 0)
    check(browser.app_redirect is not None and failures == 4 and remaining == 4,
          f"connexion par passkey après {failures} échecs : réussie, et le compteur garde ses {remaining} échecs")

    # Le blocage vise ce qui se devine, mots de passe et codes ; une passkey ne se devine pas (décision du 03/12/2026).
    fail_login(realm, address)
    time.sleep(0.5)
    check(admin.lockout(realm, user_id).get("disabled") is True, "5e échec : compte bloqué")
    browser, page, _ = log_in(realm, address, password, secret)
    check(browser.app_redirect is None, "pendant le blocage, le bon mot de passe est refusé")
    browser, page, _ = log_in_with_passkey(realm, passkey)
    state = admin.lockout(realm, user_id)
    check(browser.app_redirect is not None and state.get("disabled") is True and state.get("numFailures") == 5,
          "pendant le blocage, la passkey entre, sans lever le blocage ni remettre le compteur à zéro")
    check(wait_until_unlocked(admin, realm, user_id), "blocage levé à son terme")

    # delete_credential est coupé : une passkey ne se retire plus chez Keycloak, seulement par l'API (décision du 04/12/2026).
    passkey_id = next(credential["id"] for credential in admin.credentials(realm, user_id)
                      if credential["type"] == "webauthn-passwordless")
    browser, page, _ = log_in(realm, address, password, secret)
    time.sleep(2)
    verifier, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, {"kc_action": f"delete_credential:{passkey_id}"}))
    if page.form("kc-form-login") is not None:
        page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    if page.form("kc-otp-login-form") is not None:
        page = browser.submit(page, "kc-otp-login-form", {"otp": unused_code(secret)})
    confirm = next((form for form in page.reader.forms if any(name == "accept" for name, _ in form["buttons"])), None)
    if confirm is not None:
        browser.send(page, confirm, button=("accept", ""))
    check(any(credential["id"] == passkey_id for credential in admin.credentials(realm, user_id)),
          "kc_action=delete_credential ne retire plus une passkey")


# Des codes de secours peuvent exister sans l'application d'authentification : l'action CONFIGURE_RECOVERY_AUTHN_CODES doit rester
# ouverte, car l'activation de la double authentification enchaîne sur elle (coupée, l'activation ne donne plus aucun code), et
# elle en donne aussi à un compte sans application qui l'ouvre lui-même. Ces codes seuls ne font rien demander à la connexion :
# l'API ne compte donc que l'application comme double authentification, pour le profil comme pour l'administration, et sa
# désactivation retire aussi des codes restés seuls (décision du 04/12/2026). Ce test fige ce comportement de Keycloak.
def check_recovery_codes_alone(realm, admin):
    section("Codes de secours sans application d'authentification")
    address = new_address("codes-seuls")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    browser, page, _ = log_in(realm, address, password)
    time.sleep(2)
    verifier, challenge = pkce_pair()
    page = browser.request(authorization_url(realm, challenge, {"kc_action": "CONFIGURE_RECOVERY_AUTHN_CODES"}))
    if page.form("kc-form-login") is not None:
        page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    codes_form = page.form("kc-recovery-codes-settings-form")
    codes = codes_form["fields"].get("generatedRecoveryAuthnCodes", "").split(",") if codes_form else []
    if codes_form is not None:
        page = browser.submit(page, "kc-recovery-codes-settings-form", {"kcRecoveryCodesConfirmationCheck": "on"})
    types = sorted(credential["type"] for credential in admin.credentials(realm, user_id))
    print(f"  constat codes seuls : l'action ouverte seule donne {len(codes)} codes ({types})")
    browser, page, _ = open_login(realm)
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    check(browser.app_redirect is not None,
          f"des codes de secours seuls ne font demander aucun second facteur : le mot de passe suffit"
          f" ({'entré' if browser.app_redirect else page.text[:160]})")


# Attaque la forme Unicode des mots de passe (SS §2) : chaque page à mot de passe charge le script du thème qui les met en NFC
# avant l'envoi, et Keycloak, lui, compare les mots de passe tels qu'il les reçoit, ce qui rend ce script nécessaire.
def check_password_unicode(realm, admin):
    section("Forme Unicode des mots de passe (SS §2)")
    composed = "Café-" + secrets.token_hex(6) + "-Wf9!"
    decomposed = unicodedata.normalize("NFD", composed)
    address = new_address("unicode")
    status, _ = admin.call("POST", f"/{realm}/users", {
        "username": address, "email": address, "enabled": True, "emailVerified": True,
        "credentials": [{"type": "password", "value": composed, "temporary": False}]})
    check(status == 201 and composed != decomposed, "compte créé avec un mot de passe accentué, sous sa forme composée")

    browser, page, _ = open_login(realm)
    script = re.search(r'<script src="([^"]*/js/mot-de-passe-nfc\.js)"', page.body.decode("utf-8", errors="replace"))
    check(script is not None, "page de connexion : le script de mise en NFC est chargé")
    if script is not None:
        served = browser.request(urllib.parse.urljoin(page.url, html.unescape(script.group(1))))
        body = served.body.decode("utf-8", errors="replace")
        check(served.status == 200 and 'normalize("NFC")' in body and 'addEventListener("submit", normalizePasswords, true)' in body,
              "le script est servi, et met les mots de passe en NFC à chaque envoi de formulaire")

    browser, page, _ = open_login(realm, {"kc_action": "UPDATE_PASSWORD"})
    page = browser.submit(page, "kc-form-login", {"username": address, "password": composed})
    check(page.form("kc-passwd-update-form") is not None and "/js/mot-de-passe-nfc.js" in page.body.decode("utf-8", errors="replace"),
          "page du choix du mot de passe : le script de mise en NFC est chargé")

    browser, page, _ = log_in(realm, address, decomposed)
    check(browser.app_redirect is None and "Identifiants incorrects." in page.text,
          "sans le script, Keycloak refuse le bon mot de passe sous sa forme décomposée")
    browser, page, _ = log_in(realm, address, composed)
    check(browser.app_redirect is not None, "sous sa forme composée, celle qu'envoie le script, il est accepté")


# Attaque les sessions : rotation du jeton de rafraîchissement, inactivité, durée maximale, déconnexion.
def check_sessions(realm, admin):
    section("Sessions : rotation, inactivité, durée maximale, déconnexion (durées courtes sur le realm d'essai)")
    address = new_address("session")
    password = register_confirmed(realm, address)
    token_url = f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/token"

    def fresh_tokens():
        browser, page, verifier = log_in(realm, address, password)
        return exchange_code(realm, browser.app_redirect, verifier)[1]

    tokens = fresh_tokens()
    status, renewed = post_json(token_url, {"grant_type": "refresh_token", "client_id": CLIENT_ID, "refresh_token": tokens["refresh_token"]})
    check(status == 200, "le jeton de rafraîchissement donne de nouveaux jetons")
    status, replayed = post_json(token_url, {"grant_type": "refresh_token", "client_id": CLIENT_ID, "refresh_token": tokens["refresh_token"]})
    check(status == 400, f"l'ancien jeton de rafraîchissement, rejoué, est refusé ({replayed.get('error')})")

    status, realm_settings = admin.call("GET", f"/{realm}")
    admin.call("PUT", f"/{realm}", {"ssoSessionIdleTimeout": 4, "ssoSessionMaxLifespan": 9})
    try:
        tokens = fresh_tokens()
        time.sleep(6)
        status, answer = post_json(token_url, {"grant_type": "refresh_token", "client_id": CLIENT_ID, "refresh_token": tokens["refresh_token"]})
        check(status == 400, f"session inactive plus longtemps que la limite : fermée ({answer.get('error')})")
        tokens = fresh_tokens()
        refreshed_until = time.time()
        start = time.time()
        while time.time() - start < 13:
            time.sleep(2)
            status, answer = post_json(token_url, {"grant_type": "refresh_token", "client_id": CLIENT_ID,
                                                   "refresh_token": tokens["refresh_token"]})
            if status != 200:
                break
            tokens = answer
            refreshed_until = time.time()
        check(status == 400 and refreshed_until - start < 10, f"session active mais trop longue : fermée ({refreshed_until - start:.0f} s)")
    finally:
        admin.call("PUT", f"/{realm}", {"ssoSessionIdleTimeout": realm_settings["ssoSessionIdleTimeout"],
                                         "ssoSessionMaxLifespan": realm_settings["ssoSessionMaxLifespan"]})

    tokens = fresh_tokens()
    status, _ = post_json(f"{KEYCLOAK}/realms/{realm}/protocol/openid-connect/logout",
                          {"client_id": CLIENT_ID, "refresh_token": tokens["refresh_token"]})
    check(status in (200, 204), "déconnexion par l'application acceptée")
    status, answer = post_json(token_url, {"grant_type": "refresh_token", "client_id": CLIENT_ID, "refresh_token": tokens["refresh_token"]})
    check(status == 400, "après la déconnexion, le jeton de rafraîchissement est refusé")


# Ouvre le changement d'adresse comme l'application (kc_action=UPDATE_EMAIL) : Keycloak redemande l'identité, puis montre sa page.
# Renvoie le navigateur et la page du changement.
def open_email_change(realm, address, password):
    browser, page, _ = open_login(realm, {"kc_action": "UPDATE_EMAIL"})
    page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
    return browser, page


# Attaque le changement d'adresse (GR Compte et données personnelles) : identité redemandée, lien envoyé à la nouvelle adresse et
# valable 24 heures, ancienne adresse gardée jusqu'au clic, nouveau lien qui annule l'ancien, adresse déjà prise, puis connexion
# avec la nouvelle adresse. Les actions « mettre à jour le compte » ne doivent pas changer l'adresse sans ce lien.
def check_email_change(realm, admin):
    section("Changement d'adresse (GR Compte et données personnelles)")
    address = new_address("adresse")
    password = register_confirmed(realm, address)
    user_id = admin.user(realm, address)["id"]
    for action in ("UPDATE_PROFILE", "VERIFY_PROFILE"):
        target = new_address("detour")
        browser, page, _ = open_login(realm, {"kc_action": action})
        page = browser.submit(page, "kc-form-login", {"username": address, "password": password})
        form = next((form for form in page.reader.forms if form["id"] and "update" in form["id"].lower()), None)
        if form is not None and "email" in form["fields"]:
            browser.submit(page, form["id"], {"email": target})
        check(admin.user(realm, address) is not None and admin.user(realm, target) is None,
              f"kc_action={action} : l'adresse ne change pas sans lien de confirmation")

    browser, page = open_email_change(realm, address, password)
    check(page.form("kc-update-email-form") is not None, "le changement d'adresse redemande l'identité, puis montre sa page")
    check_wording(page.text, "page du changement d'adresse")
    first = new_address("premiere")
    page = browser.submit(page, "kc-update-email-form", {"email": first})
    check(first in page.text and browser.app_redirect is None, "demande envoyée : la page dit où part le lien")
    check_wording(page.text, "page « e-mail de confirmation envoyé »")
    check(admin.user(realm, address) is not None and admin.user(realm, first) is None,
          "tant que le lien n'est pas ouvert, l'ancienne adresse reste celle du compte")
    message = wait_for_email(first, "Confirme ta nouvelle adresse e-mail WalletFlow")
    check(message is not None, "e-mail de confirmation reçu à la nouvelle adresse")
    if message is None:
        return
    check_wording(message["Text"] + " " + message["HTML"], "e-mail de changement d'adresse")
    first_link = link_in(message)
    payload = jwt_payload(urllib.parse.parse_qs(urllib.parse.urlparse(first_link).query).get("key", [""])[0])
    check(payload["exp"] - payload["iat"] == 86400, f"lien de changement d'adresse valable 24 heures ({payload['exp'] - payload['iat']} s)")
    check(not [mail for mail in emails_to(address) if "nouvelle adresse" in mail["Subject"]],
          "Keycloak n'écrit pas à l'ancienne adresse : l'API la prévient quand elle voit la nouvelle (GR Compte)")

    taken = new_address("prise")
    register_confirmed(realm, taken)
    browser, page = open_email_change(realm, address, password)
    page = browser.submit(page, "kc-update-email-form", {"email": taken})
    check("Cette adresse e-mail est déjà utilisée." in page.text and admin.user(realm, address) is not None,
          "adresse déjà prise : Keycloak le dit, et rien ne change (comme l'inscription, D2)")

    time.sleep(31)
    second = new_address("seconde")
    browser, page = open_email_change(realm, address, password)
    page = browser.submit(page, "kc-update-email-form", {"email": second})
    second_message = wait_for_email(second, "Confirme ta nouvelle adresse e-mail WalletFlow")
    page = Browser().request(first_link)
    check("annulée" in page.text and admin.user(realm, first) is None, "un nouveau lien annule l'ancien (GR Compte)")
    if second_message is None:
        check(False, "e-mail de confirmation reçu pour la seconde demande")
        return
    page = Browser().request(link_in(second_message))
    check(second in page.text, "le lien ouvert, Keycloak dit la nouvelle adresse")
    check_wording(page.text, "page « adresse e-mail changée »")
    user = admin.user(realm, second)
    check(user is not None and user["id"] == user_id and user.get("emailVerified") is True and admin.user(realm, address) is None,
          "après le clic, le compte porte la nouvelle adresse, confirmée")
    events = admin.call("GET", f"/{realm}/events?" + urllib.parse.urlencode({"user": user_id, "type": "UPDATE_EMAIL"}))[1]
    check(any((event.get("details") or {}).get("previous_email") == address for event in events),
          "le changement est noté dans les événements de Keycloak, avec l'ancienne adresse")
    browser, page, _ = log_in(realm, second, password)
    check(browser.app_redirect is not None, "connexion avec la nouvelle adresse")
    browser, page, _ = log_in(realm, address, password)
    check(browser.app_redirect is None, "l'ancienne adresse ne connecte plus")


# Attaque la connexion avec un mot de passe géant : Keycloak doit répondre vite, sans planter.
def check_huge_password(realm):
    section("Mot de passe géant à la connexion")
    browser, page, _ = open_login(realm)
    start = time.time()
    try:
        page = browser.submit(page, "kc-form-login", {"username": new_address("geant"), "password": "A1!a" * 250_000})
        elapsed = time.time() - start
        check(elapsed < 5 and page.status < 500, f"1 Mo de mot de passe : réponse HTTP {page.status} en {elapsed:.1f} s")
    except Exception as error:
        check(False, f"1 Mo de mot de passe : {error}")


# Coupe Mailpit et regarde ce que voit l'utilisateur qui s'inscrit (GR : « l'application invite à le redemander plus tard »).
def check_smtp_down(realm, admin, compose_directory):
    section("Inscription quand l'e-mail de confirmation ne peut pas partir")
    subprocess.run(["docker", "compose", "stop", "mailpit"], cwd=compose_directory, check=True, capture_output=True)
    try:
        address = new_address("sans-smtp")
        browser, page = register(realm, address)
        print(f"  constat sans SMTP : HTTP {page.status}, page « {page.text[:200]} », compte créé = {admin.user(realm, address) is not None}")
        check("L'e-mail n'a pas pu partir. Réessaie plus tard avec « Mot de passe oublié »" in page.text,
              "l'utilisateur est invité à réessayer plus tard, par « Mot de passe oublié » (l'adresse est déjà prise)")
        check_wording(page.text, "page sans SMTP")
    finally:
        subprocess.run(["docker", "compose", "start", "mailpit"], cwd=compose_directory, check=True, capture_output=True)
    time.sleep(2)
    request_reset(realm, address)
    reset_message = wait_for_email(address, "Choisis un nouveau mot de passe WalletFlow")
    if reset_message is not None:
        Browser().request(link_in(reset_message))
    check(wait_for_email(address, "Confirme ton adresse e-mail WalletFlow") is not None,
          "Mailpit revenu : « Mot de passe oublié » renvoie le lien de confirmation qui manquait")


# Lance toutes les attaques et sort en erreur si un contrôle a raté.
def main():
    parts = {
        "client": lambda admin: check_client_rules(TEST_REALM, admin),
        "inscription": lambda admin: check_registration(TEST_REALM, admin),
        "oubli": lambda admin: check_password_reset(TEST_REALM, admin),
        "double": lambda admin: check_two_factor(TEST_REALM, admin),
        "blocage": lambda admin: check_lockout(TEST_REALM, admin),
        "sessions": lambda admin: check_sessions(TEST_REALM, admin),
        "adresse": lambda admin: check_email_change(TEST_REALM, admin),
        "geant": lambda admin: check_huge_password(TEST_REALM),
        "passkey": lambda admin: check_passkeys(TEST_REALM, admin),
        "unicode": lambda admin: check_password_unicode(TEST_REALM, admin),
        "codes": lambda admin: check_recovery_codes_alone(TEST_REALM, admin),
    }
    parser = argparse.ArgumentParser(description="Attaque le realm walletflow d'un Keycloak local.")
    parser.add_argument("--sans-smtp", action="store_true", help="arrête Mailpit un instant pour tester la panne d'envoi")
    parser.add_argument("--garder", action="store_true", help="garde le realm d'essai à la fin, pour l'examiner")
    parser.add_argument("--parties", nargs="+", choices=list(parts), default=list(parts),
                        help="ne lance que ces parties (toutes par défaut)")
    arguments = parser.parse_args()
    admin = Admin()
    check_real_realm(admin)
    create_test_realm(admin)
    try:
        for name in arguments.parties:
            parts[name](admin)
        if arguments.sans_smtp:
            check_smtp_down(TEST_REALM, admin, COMPOSE_DIRECTORY)
    finally:
        if not arguments.garder:
            admin.call("DELETE", f"/{TEST_REALM}")
    print()
    if failures:
        print(f"{len(failures)} contrôle(s) en échec.")
        sys.exit(1)
    print("Tous les contrôles passent.")


if __name__ == "__main__":
    main()
