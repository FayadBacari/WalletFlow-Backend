# Rapport d'attaque du backend

Livrable de la phase 7 du [plan](plan-d-attaque-backend.md). Les tests verts ne suffisent pas : chaque module a été
attaqué. Méthodes employées :
- mutations, pour vérifier que les tests voient un bug introduit exprès ;
- courses provoquées, pour forcer deux opérations à se croiser ;
- entrées hostiles et propriétés générées ;
- suppressions concurrentes.

Ce rapport dit ce qui a été trouvé, ce qui a été corrigé et ce qui reste.

## 1. Isolation entre utilisateurs (transverse)

| Attaque | Résultat |
|---|---|
| Un pirate appelle les 15 routes à identifiant avec chacun des 8 identifiants d'un autre utilisateur, corps valides à l'appui (`IsolationTests`) | 120 appels, tous 404 ; les données de la victime (export) sont inchangées |
| Filtres de liste et de graphique avec un compte ou une catégorie d'un autre | Liste vide, total 0, ou 404 identique à celui d'une catégorie inexistante : aucun moyen de deviner qu'elle existe |
| Mutation : politique RLS ouverte (`USING (true)`) sur les alertes, les paiements ou les abonnements | Aucune fuite : le filtre EF suffit seul |
| Mutation : RLS **et** filtre EF ouverts sur les alertes | Le test échoue : le pirate supprime l'alerte de la victime (204). Le test voit donc une vraie fuite |
| MPD : 70 tests SQL, 12 mutations du schéma (RLS non forcée, politique ouverte, colonnes modifiables…) | 12 sur 12 détectées |

Les limites de débit par utilisateur (120 jetons, 10 opérations coûteuses par heure) répondaient 429 avant la
vérification de propriété. Le test donne donc un pirate neuf à chaque route, pour que chaque appel prouve
vraiment le 404.

## 2. Users et Keycloak

- **Suppression du compte pour inactivité** : la suppression ne marquait pas le profil « en cours de
  suppression ». Une alerte ou un import pouvait donc encore écrire pendant l'effacement. Le premier correctif
  échouait à chaque exécution : le rôle `walletflow_systeme` n'avait pas le droit de marquer le profil, et aucun
  test ne couvrait ce chemin (audit du 12/12/2026, C1). **Corrigé le 13/12/2026** : le droit et sa politique RLS
  sont ajoutés, le profil est marqué avant l'effacement des modules, et le test
  `RgpdTests.Un_compte_inactif_depuis_24_mois_et_prevenu_est_supprime_par_la_tache_quotidienne` rejoue la
  suppression de bout en bout par la tâche quotidienne.
- **Comportement réel de Keycloak** : la stratégie de sécurité a été vérifiée sur un Keycloak 26.8.2 local
  (jeton de rafraîchissement rejoué, compte de service), et son texte corrigé là où il promettait plus que ce
  que fait Keycloak.
- **Compte supprimé recréé** : avec un jeton encore valide, une requête faite juste après la suppression recréait un
  profil vide, avec l'adresse e-mail. Trouvé le 16/12/2026 en rejouant la suppression dans un vrai Keycloak.
  **Corrigé** : l'API vérifie auprès de Keycloak que le compte existe avant de créer un profil
  (`ComptesKeycloakTests.Un_jeton_encore_valide_ne_recree_pas_le_profil_d_un_compte_supprime`).

## 3. Banking (Salt Edge)

- **Mutations** : 23 sur 23 tuées. Elles visaient :
  - la signature des callbacks et leur âge maximal ;
  - les états de connexion ;
  - la limite de 5 connexions et son verrou ;
  - le masquage des noms de compte.
- **Entrées hostiles** : un nom de banque ou de compte contenant NUL, des caractères de contrôle ou un emoji
  coupé en deux faisait échouer l'enregistrement. PostgreSQL refuse NUL, et une moitié d'emoji n'est pas de
  l'UTF-8 valide. **Corrigé** par `Textes.Enregistrable` et `Textes.Couper`, appliqués à tout texte venu de
  Salt Edge (banques, comptes, marchands, abonnements). Un nom vide après nettoyage reprend le code de la
  banque.
- **Limite de débit** : derrière un CGNAT, des centaines d'utilisateurs partagent une adresse IP. La limite
  générale est donc comptée par utilisateur authentifié ; la limite par adresse ne vise que les appels sans
  jeton.
- **Pools de connexions** bornés (`ConnexionsMaxApi`, `ConnexionsMaxSysteme`) ; dimensionnement dans
  [deploiement.md](deploiement.md).

## 4. Ledger

- **Mutations** : 25 sur 25 tuées.
  - Deux mutants de verrou ont d'abord survécu : le test de course dépendait du hasard.
  - Il est devenu déterministe : un déclencheur `pg_sleep` retient l'import, le test attend que PostgreSQL
    signale l'attente, puis lance l'opération concurrente.
  - Les deux mutants ont alors été tués.
- **Course 1, règle posée pendant un import** : la règle s'applique aussi aux paiements importés. Le test est
  déterministe.
- **Course 2, compte supprimé pendant un import** : l'import pouvait recréer des paiements après
  l'effacement. **Corrigé** de deux façons :
  - l'import prend ses verrous, puis vérifie que le compte existe encore ;
  - la suppression prend le verrou exclusif du classement.

  Le test vérifie qu'il ne reste aucun paiement.
- **Pagination** : la condition du curseur ne servait pas de borne à l'index. Une page au milieu de
  104 500 paiements prenait 19 ms, et le coût grandissait avec la profondeur. **Corrigé** : 0,1 ms (§8).
  Deux mutants du curseur ont été tués : borne supprimée, départage supprimé.
- **Marchands** : la clé d'un marchand au nom non latin n'est plus vide.

## 5. Subscriptions

- **Mutations** : 18 sur 19 tuées. Le survivant (`>` remplacé par `>=` dans le départage des séries du
  détecteur) est équivalent : les deux choix donnent des séries de même longueur.
- **Bug de redétection** : trois débits rattachés d'un coup à un abonnement étaient redétectés dans la même
  passe. Le message échouait alors en boucle (« Prelevement cannot be tracked »). **Corrigé**, avec un test
  d'intégration.
- **Propriétés générées** (CsCheck) :
  - deux à quatre abonnements entremêlés chez le même marchand sont tous retrouvés séparément ;
  - tout jour de facturation ramené à la longueur du mois (le 31 devient le 28 ou le 29 en février) donne un
    abonnement mensuel complet.

  Ces propriétés ont tué deux mutants qu'un test simple laissait passer.
- **Calendrier** (`DetecteurCalendrierTests`) : un prélèvement le 31 reste mensuel malgré un février bissextile, un
  prélèvement décalé au lundi aussi, et un abonnement annuel pris un 29 février reste annuel les années
  suivantes.
- **Débit arrivé en retard** : il est comparé au débit qui le précède dans le temps, pas au dernier importé.
- **Suppression concurrente** : les modifications et la suppression prennent le verrou de l'utilisateur.

## 6. Notifications

- **Mutations** : 8 sur 8 tuées.
  - Le dernier survivant, `return lignes == 1` remplacé par `return true`, publiait un e-mail pour une
    alerte jamais insérée. Le gestionnaire ignorait ensuite cet e-mail, ce qui ne se voyait de nulle part.
  - Il est tué par le test de contrat de l'adaptateur (`DepotAlertesTests`) : la seconde insertion du même
    événement doit répondre « pas nouvelle ».
- **Idempotence** : un événement publié 5 fois donne 1 alerte et 1 e-mail (`ON CONFLICT DO NOTHING` sur
  utilisateur et événement).
- **Courses** :
  - aucune alerte n'est créée pour un compte en cours de suppression, ni pour un abonnement ou une connexion
    déjà supprimés ;
  - une alerte lue avant l'envoi de son e-mail ne part pas ;
  - une panne SMTP ne perd pas l'alerte : reprises 10 s et 1 min, puis 10 min, 1 h et 6 h.
- **Contenu des e-mails** : texte brut, sans montant ni lien. Une propriété vérifie que tout nom nettoyé
  s'encode en UTF-8 strict.
- **Configuration** : le mode `Dossier` était la valeur par défaut d'`appsettings.json`. Un oubli de
  configuration en production aurait écrit les e-mails, adresse du destinataire comprise, sur le disque du
  serveur sans les envoyer. **Corrigé** : `Smtp` devient le défaut, `Dossier` est refusé hors développement,
  et l'API ne démarre pas sans serveur SMTP.

## 7. RGPD, contrat et déploiement

| Contrôle | Résultat |
|---|---|
| Export (`RgpdTests`) | Contient les identifiants de toutes les données de l'utilisateur (profil, connexions et comptes, paiements, catégories, règles, abonnements, alertes) et aucun de ceux d'un autre utilisateur |
| Suppression du compte | Toutes les tables qui portent `id_utilisateur` (lues dans `information_schema`, donc une table ajoutée plus tard est vérifiée aussi) tombent à 0 ligne ; compte Keycloak et client Salt Edge supprimés ; les lignes d'un autre utilisateur sont inchangées |
| Contrat OpenAPI | Avant : 27 des 30 opérations annonçaient un 200 sans schéma, et aucune authentification n'était déclarée. Après : réponses typées par le compilateur (`Results<Ok<T>, ProblemHttpResult>`), schéma Bearer, 401 et erreur ProblemDetails communes, instantané versionné vérifié par un test |
| Schéma réel contre modèles EF | Le test a trouvé deux colonnes déclarées `varchar` dans EF et `text` en base (nom d'abonnement, nom du sujet d'une alerte). **Corrigé** |
| Démarrage en production (même configuration que le job `image` de la CI) | Santé 200 ; appel sans jeton : 401 en ProblemDetails, avec les en-têtes de sécurité ; OpenAPI et Scalar non servis ; callback non signé refusé ; options incomplètes : refus de démarrer |
| Image conteneur | Base `aspnet:10.0-noble-chiseled-extra`, non root. Les fichiers de verrouillage NuGet couvrent linux-x64, donc la publication se restaure en mode verrouillé. L'image elle-même n'a pas été construite sur le poste (pas de Docker) : le job `image` de la CI la construit et la démarre à chaque passage |

## 8. Performance : un million de paiements

Script : `database/perf/mesurer.sh`. Il crée une base jetable, la migre, insère 1 000 000 de paiements (324 Mo)
et mesure les requêtes sous le rôle `walletflow_api`, donc avec la RLS. Données : 199 utilisateurs à 4 500
paiements et un utilisateur extrême à 104 500 paiements (25 mois d'historique). Mesures sur PostgreSQL 18.6
local, cache chaud.

| Requête | Utilisateur extrême | Utilisateur ordinaire |
|---|---|---|
| Première page de la liste | 0,3 à 0,7 ms | 0,08 ms |
| Page au milieu de l'historique | 19 ms avant correction, **0,1 ms** après | — |
| Liste filtrée sur une catégorie | 0,2 ms | — |
| Répartition d'un mois | 0,8 ms | 0,06 ms |
| Évolution sur 12 mois de deux catégories | 18 ms | 0,7 ms |
| Historique des débits de 50 marchands (détection) | 8,9 ms | 0,7 ms |
| Paquet d'import de 500 paiements (recherche des connus) | 0,6 ms | — |
| Règle appliquée à un marchand | 8,6 ms | — |
| Export complet | 56 ms (tri de 7 Mo sur disque) | — |

Aucun nouvel index n'est justifié : les index du MPD servent chaque requête.

## 9. Risques restants

| Risque | Pourquoi il reste | Piste |
|---|---|---|
| Import du Ledger traité en file séquentielle | Choisi pour l'ordre et la simplicité des verrous ; c'est la première limite de débit à l'échelle | File partitionnée par utilisateur quand la charge le demandera |
| Export construit en mémoire | 104 500 paiements donnent un fichier de plusieurs dizaines de Mo, produit en une fois | Écriture en flux si un utilisateur dépasse ce volume |
| Pas de réponses réelles de Salt Edge dans les tests | Compte Salt Edge pas encore créé | Voir les [écarts au plan](ecarts-au-plan.md) |
| Image jamais démarrée sur le poste | Docker absent | Job `image` de la CI |
| Curseur des alertes : départage par identifiant non attaqué | Les identifiants UUID v7 suivent la date de création, donc un mutant serait équivalent sur les données de test | Accepté |
