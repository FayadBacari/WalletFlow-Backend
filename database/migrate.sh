#!/usr/bin/env bash
# Fait évoluer une base de WalletFlow sans jamais la recréer : applique, dans l'ordre de leur numéro, les migrations de
# database/migrations qui n'y sont pas encore passées. Une base vide reçoit ainsi tout le schéma, et une base existante seulement
# ce qui lui manque.
#
# Chaque migration passe dans sa propre transaction, avec la ligne qui la note dans l'historique : elle passe en entier, ou pas
# du tout. L'historique (walletflow_migrations.migration_appliquee) garde le numéro, le nom et l'empreinte SHA-256 de chaque
# fichier : un fichier modifié après son passage est refusé, au lieu de laisser la base et le dépôt se contredire. Il vit dans son
# propre schéma, auquel le rôle de l'API n'a aucun accès. Deux lancements en même temps ne passent jamais deux fois la même
# migration : chaque transaction prend le verrou des migrations, puis seulement regarde si sa migration est déjà passée.
#
# Une migration ne contient ni BEGIN, ni COMMIT, ni ROLLBACK : ce script ouvre et ferme sa transaction. Son fichier se nomme
# NNN_nom.sql, avec un numéro à trois chiffres et un nom en minuscules, chiffres et tirets bas.
#
# Usage :
#   database/migrate.sh              applique les migrations qui manquent.
#   database/migrate.sh --baseline   adopte une base créée avant cet outil par le script du MPD. Le script construit une base
#                                    jetable, migration après migration, et compare tout son schéma à celui de la base
#                                    (database/tests/describe-schema.sql) : les migrations jusqu'à la première qui donne le
#                                    même schéma sont notées comme passées, sans être lancées, puis les suivantes sont
#                                    appliquées. Refusé sur une base sans le schéma de WalletFlow, sur une base dont le schéma ne
#                                    correspond à aucune migration, ou qui a déjà un historique. Le compte doit pouvoir créer
#                                    une base.
#
# Réglages, par variables d'environnement :
#   PGHOST, PGPORT, PGDATABASE, PGUSER  La base, avec un compte administrateur de PostgreSQL : les migrations changent le schéma.
#                                       Le mot de passe passe par PGPASSWORD ou ~/.pgpass, jamais par la ligne de commande.
#   MIGRATIONS_FOLDER                   Le dossier des migrations, database/migrations par défaut. Les tests en donnent un autre.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
folder="${MIGRATIONS_FOLDER:-$here/migrations}"
describe="$here/tests/describe-schema.sql"

# La clé du verrou que prend chaque migration : « WFmigrat » écrit en octets ASCII.
lock_key=6288834229144019316

# La base jetable d'une adoption, effacée à la fin quoi qu'il arrive.
scratch_db=""
cleanup() {
    if [ -n "$scratch_db" ]; then
        dropdb --if-exists "$scratch_db" 2> /dev/null || true
    fi
}
trap cleanup EXIT

# Arrête le script sur une erreur, en disant laquelle.
fail() {
    echo "ÉCHEC : $1" >&2
    exit 1
}

# Lance psql sans réglage personnel, arrêté à la première erreur.
run_psql() {
    psql -X -q -v ON_ERROR_STOP=1 "$@"
}

# Donne l'empreinte SHA-256 d'un fichier.
sha256_of() {
    if command -v sha256sum > /dev/null; then
        sha256sum "$1" | cut -d ' ' -f 1
    else
        shasum -a 256 "$1" | cut -d ' ' -f 1
    fi
}

# Décrit le schéma public d'une base (voir describe-schema.sql).
schema_of() {
    psql -X -d "$1" -tA -F ' | ' -v ON_ERROR_STOP=1 -f "$describe"
}

# Crée l'historique s'il n'existe pas encore. Un nouveau schéma n'accorde rien à PUBLIC : seul le compte administrateur y a accès.
create_history() {
    run_psql --single-transaction > /dev/null <<SQL
SET LOCAL client_min_messages = warning;
SELECT pg_advisory_xact_lock($lock_key);
CREATE SCHEMA IF NOT EXISTS walletflow_migrations;
CREATE TABLE IF NOT EXISTS walletflow_migrations.migration_appliquee (
    numero           INTEGER      PRIMARY KEY,
    nom              VARCHAR(200) NOT NULL UNIQUE,
    empreinte        CHAR(64)     NOT NULL,
    date_application TIMESTAMPTZ  NOT NULL DEFAULT now()
);
SQL
}

# Note une migration comme passée, sans la lancer : seulement pour adopter une base créée par le script du MPD.
record_without_running() {
    run_psql --single-transaction -v cle="$lock_key" -v numero="$1" -v nom="$2" -v empreinte="$3" > /dev/null <<'SQL'
SELECT pg_advisory_xact_lock(:cle) \gset
INSERT INTO walletflow_migrations.migration_appliquee (numero, nom, empreinte) VALUES (:numero, :'nom', :'empreinte');
SQL
}

# Dans une seule transaction, sous le verrou : regarde si la migration est déjà passée, la refuse si son fichier a changé
# depuis, sinon la passe et la note dans l'historique. Affiche « appliquee » ou « deja ». Comme la vérification se fait sous
# le verrou, deux lancements simultanés ne passent jamais deux fois la même migration, et le second dit seulement « deja ».
apply_if_missing() {
    run_psql --single-transaction -tA -v cle="$lock_key" -v fichier="$1" -v numero="$2" -v nom="$3" -v empreinte="$4" <<'SQL'
SELECT pg_advisory_xact_lock(:cle) \gset
SELECT coalesce((SELECT empreinte FROM walletflow_migrations.migration_appliquee WHERE numero = :numero), '') AS notee \gset
SELECT :'notee' <> '' AND :'notee' <> :'empreinte' AS modifiee, :'notee' = '' AS a_lancer \gset
\if :modifiee
DO $$ BEGIN RAISE EXCEPTION 'MIGRATION_MODIFIEE'; END $$;
\elif :a_lancer
\i :fichier
INSERT INTO walletflow_migrations.migration_appliquee (numero, nom, empreinte) VALUES (:numero, :'nom', :'empreinte');
\echo appliquee
\else
\echo deja
\endif
SQL
}

baseline=false
case "${1:-}" in
    '') ;;
    --baseline) baseline=true ;;
    *) fail "argument inconnu : $1 (seul --baseline est accepté)." ;;
esac

[ -d "$folder" ] || fail "le dossier des migrations n'existe pas : $folder"

# Les migrations, dans l'ordre de leur numéro : chaque nom est vérifié, et aucun numéro ne se répète.
migrations=()
previous_number=0
for file in "$folder"/*.sql; do
    [ -e "$file" ] || continue
    name="$(basename "$file")"
    [[ "$name" =~ ^[0-9]{3}_[a-z0-9_]+\.sql$ ]] || fail "le nom de la migration $name ne suit pas la forme NNN_nom.sql."
    number=$((10#${name:0:3}))
    [ "$number" -gt "$previous_number" ] || fail "le numéro de la migration $name est déjà pris."
    if grep -qiE '^[[:space:]]*(BEGIN|COMMIT|ROLLBACK)[[:space:]]*;' "$file"; then
        fail "la migration $name ouvre ou ferme sa propre transaction : migrate.sh s'en charge."
    fi
    migrations+=("$file")
    previous_number=$number
done

[ "${#migrations[@]}" -gt 0 ] || fail "aucune migration dans $folder."

first_name="$(basename "${migrations[0]}")"
[ "$((10#${first_name:0:3}))" = "1" ] || fail "la première migration doit porter le numéro 001."

create_history

if [ "$baseline" = true ]; then
    [ "$(run_psql -tA -c "SELECT count(*) FROM walletflow_migrations.migration_appliquee")" = "0" ] \
        || fail "cette base a déjà un historique : --baseline ne sert qu'à adopter une base créée avant l'outil."
    [ "$(run_psql -tA -c "SELECT to_regclass('public.utilisateur') IS NOT NULL")" = "t" ] \
        || fail "cette base n'a pas le schéma de WalletFlow : lance migrate.sh sans --baseline pour le créer."

    # Une base jetable reçoit les migrations une par une : la première qui donne exactement le schéma de la base dit jusqu'où
    # la base est déjà arrivée.
    target_schema="$(schema_of "${PGDATABASE:?Le réglage PGDATABASE, la base à adopter, manque.}")"
    scratch_db="walletflow_adoption_$$_$RANDOM"
    createdb "$scratch_db" || fail "la base jetable de l'adoption ne peut pas être créée : le compte doit pouvoir créer une base."
    matched_count=0
    index=0
    for file in "${migrations[@]}"; do
        index=$((index + 1))
        PGDATABASE="$scratch_db" run_psql --single-transaction -f "$file" > /dev/null \
            || fail "la migration $(basename "$file") ne passe pas sur la base jetable de l'adoption."
        if [ "$(schema_of "$scratch_db")" = "$target_schema" ]; then
            matched_count=$index
            break
        fi
    done
    [ "$matched_count" -gt 0 ] \
        || fail "le schéma de cette base ne correspond à aucune migration : elle n'a pas été créée par le script du MPD, ou elle a été changée à la main."

    for file in "${migrations[@]:0:$matched_count}"; do
        name="$(basename "$file")"
        record_without_running "$((10#${name:0:3}))" "$name" "$(sha256_of "$file")"
        echo "Adoptée : $name, notée comme passée sans être lancée."
    done
fi

applied_count=0
for file in "${migrations[@]}"; do
    name="$(basename "$file")"
    number=$((10#${name:0:3}))
    checksum="$(sha256_of "$file")"

    if ! outcome="$(apply_if_missing "$file" "$number" "$name" "$checksum" 2> "${TMPDIR:-/tmp}/migrate-$$.err")"; then
        if grep -q "MIGRATION_MODIFIEE" "${TMPDIR:-/tmp}/migrate-$$.err"; then
            rm -f "${TMPDIR:-/tmp}/migrate-$$.err"
            fail "la migration $name a changé depuis son passage : écris une nouvelle migration au lieu de la modifier."
        fi
        cat "${TMPDIR:-/tmp}/migrate-$$.err" >&2
        rm -f "${TMPDIR:-/tmp}/migrate-$$.err"
        fail "la migration $name a échoué : sa transaction est annulée, rien n'en reste."
    fi
    rm -f "${TMPDIR:-/tmp}/migrate-$$.err"

    # Seule la dernière ligne compte : une migration peut afficher autre chose avant.
    if [ "${outcome##*$'\n'}" = "appliquee" ]; then
        echo "Appliquée : $name"
        applied_count=$((applied_count + 1))
    fi
done

last="$(run_psql -tA -c "SELECT coalesce(max(numero), 0) FROM walletflow_migrations.migration_appliquee")"
echo "$applied_count migration(s) appliquée(s). La base est à la migration $(printf '%03d' "$last")."
