-- Décrit le schéma public d'une base de WalletFlow par son catalogue : colonnes dans leur ordre, contraintes et index avec leur
-- définition, déclencheurs, fonctions avec leurs réglages et l'empreinte de leur corps, et tous les droits. Deux bases au même
-- schéma donnent la même description : les tests de la sauvegarde et des migrations comparent ainsi une base à une autre, et
-- migrate.sh --baseline s'en sert pour reconnaître une base créée par le script du MPD. PostgreSQL écrit lui-même le texte des
-- contraintes et des index (pg_get_constraintdef, pg_get_indexdef) : deux bases créées par le même SQL ont le même texte, et
-- une contrainte écrite autrement dans une migration se voit ici. Une restauration relit ce texte, et PostgreSQL réécrit alors
-- une liste « IN » d'un CHECK autrement (conversions de type, parenthèses autour de la liste et de chaque valeur), sans en
-- changer le sens : ces écarts-là, et eux seuls, sont effacés avant la comparaison. Une colonne est décrite par son rang dans
-- sa table, et non par son numéro : une colonne retirée par une migration laisse un trou dans les numéros, qu'une base neuve
-- n'a pas, sans rien changer à l'ordre des colonnes.
--
-- Lancement : psql -X -tA -F ' | ' -v ON_ERROR_STOP=1 -d <base> -f database/tests/describe-schema.sql
SELECT 'colonne', table_name, lpad(row_number() OVER (PARTITION BY table_name ORDER BY ordinal_position)::text, 3, '0') || ' ' || column_name,
       data_type || coalesce('(' || character_maximum_length || ')', ''), is_nullable,
       coalesce(column_default, '') || CASE WHEN is_identity = 'YES' THEN ' identité ' || identity_generation ELSE '' END, ''
FROM information_schema.columns WHERE table_schema = 'public'
UNION ALL
SELECT 'contrainte', conrelid::regclass::text, conname,
       regexp_replace(
           regexp_replace(
               regexp_replace(pg_get_constraintdef(oid), '::(character varying|text)(\[\])?', '', 'g'),
               '\(''([^'']*)''\)', '''\1''', 'g'),
           'ANY \(\(ARRAY\[([^]]*)\]\)\)', 'ANY (ARRAY[\1])', 'g'),
       condeferrable::text, condeferred::text, ''
FROM pg_constraint WHERE connamespace = 'public'::regnamespace
UNION ALL
SELECT 'index', tablename, indexname, indexdef, '', '', '' FROM pg_indexes WHERE schemaname = 'public'
UNION ALL
SELECT 'declencheur', c.relname, t.tgname, pg_get_triggerdef(t.oid), '', '', ''
FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid
WHERE c.relnamespace = 'public'::regnamespace AND NOT t.tgisinternal
UNION ALL
SELECT 'fonction', p.proname, pg_get_function_identity_arguments(p.oid),
       p.prosecdef::text || ' ' || pg_get_function_result(p.oid) || ' ' || l.lanname,
       coalesce(array_to_string(p.proconfig, ','), ''), coalesce(p.proacl::text, ''), md5(p.prosrc)
FROM pg_proc p JOIN pg_language l ON l.oid = p.prolang WHERE p.pronamespace = 'public'::regnamespace
UNION ALL
SELECT 'droit_table', c.relname, coalesce(c.relacl::text, ''), '', '', '', ''
FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
UNION ALL
SELECT 'droit_colonne', a.attrelid::regclass::text, a.attname, a.attacl::text, '', '', ''
FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid
WHERE c.relnamespace = 'public'::regnamespace AND a.attacl IS NOT NULL
UNION ALL
SELECT 'droit_schema', nspname, coalesce(nspacl::text, ''), '', '', '', '' FROM pg_namespace WHERE nspname = 'public'
ORDER BY 1, 2, 3, 4, 5, 6, 7;
