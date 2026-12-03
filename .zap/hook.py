# Crochet d'OWASP ZAP (option --hook de zap-api-scan.py) : ajoute à chaque requête les en-têtes fixes du compte d'administrateur
# préparé par .zap/compte-admin.py (son installation, et HTTPS dit par le proxy), puis branche .zap/en-tetes-variables.js, qui
# pose le jeton d'accès renouvelé et une adresse IP tirée au hasard. ZAP attaque ainsi aussi les routes qui demandent un jeton,
# une installation enregistrée, la double authentification et le rôle d'administrateur, sans que les limites de débit par
# adresse n'arrêtent l'attaque.
import json

HEADERS_FILE = "/zap/wrk/en-tetes.json"
CODES_FILE = "/zap/wrk/codes.json"
HEADERS_SCRIPT = "en-tetes-variables.js"
SCRIPT_ENGINES = ["Oracle Nashorn", "Graal.js"]


# Appelé par zap-api-scan.py une fois ZAP démarré : une règle de remplacement par en-tête fixe, pour toutes les requêtes, puis le
# script des en-têtes variables, avec le même moteur JavaScript que les scripts de zap-api-scan.py.
def zap_started(zap, target):
    with open(HEADERS_FILE, encoding="utf-8") as headers_file:
        headers = json.load(headers_file)

    for name, value in headers.items():
        zap.replacer.add_rule(
            description="Compte de l'attaque : " + name,
            enabled="true",
            matchtype="REQ_HEADER",
            matchregex="false",
            matchstring=name,
            replacement=value)

    available_engines = [engine.split(" : ")[1] for engine in zap.script.list_engines]
    engine = next(name for name in SCRIPT_ENGINES if name in available_engines)
    zap.script.load(
        scriptname=HEADERS_SCRIPT,
        scripttype="httpsender",
        scriptengine=engine,
        filename="/zap/wrk/" + HEADERS_SCRIPT)
    zap.script.enable(HEADERS_SCRIPT)
    print("Jeton renouvelé et adresse IP variable branchés, avec le moteur " + engine + ".")


# Appelé par zap-api-scan.py juste avant l'arrêt de ZAP : écrit ce que l'attaque a fait, pour prouver ce qu'elle a couvert. Les
# réponses par code disent si le jeton a tenu (401) et si la limite de débit a refusé une partie de l'attaque (429) ; elles vont
# aussi dans codes.json, que la CI vérifie ensuite (.zap/compte-admin.py couverture). L'avancement dit si l'attaque a fini, ou si
# sa durée maximale l'a coupée. Une lecture ratée est écrite, sans arrêter ZAP : sans codes.json, la CI échoue.
def zap_pre_shutdown(zap):
    try:
        codes = zap.stats.all_sites_stats(keyprefix="stats.code")
        print("Réponses de l'API pendant toute l'analyse, par code : " + json.dumps(codes, sort_keys=True))
        with open(CODES_FILE, "w", encoding="utf-8") as codes_file:
            json.dump(codes, codes_file)
        for scan in zap.ascan.scans:
            print("Attaque " + str(scan.get("id")) + " : état " + str(scan.get("state")) + ", avancement "
                  + str(scan.get("progress")) + " %, " + str(scan.get("reqCount")) + " requêtes.")
    except Exception as error:
        print("Les chiffres de ZAP n'ont pas pu être lus : " + repr(error))
