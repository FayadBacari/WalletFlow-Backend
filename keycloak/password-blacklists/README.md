# Mots de passe interdits

`ncsc-100k.txt` est la liste de la règle `passwordBlacklist` du realm `walletflow` (SS §2) : Keycloak refuse tout mot de passe
qui y figure, majuscules ignorées.

- **Source** : `Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt` du dépôt SecLists
  (github.com/danielmiessler/SecLists, licence MIT), téléchargé le 3 décembre 2026 : 835 538 octets, SHA-256
  `c2e5696882c603b76bb67a47ee970897e5a76fc4c3f5547abe3d0ca340c576e0`. Ce sont les 100 000 mots de passe les plus utilisés
  publiés par le NCSC britannique, tirés des fuites de Have I Been Pwned.
- **Transformation** : chaque ligne mise en minuscules, comme Keycloak l'exige, puis les doublons retirés, dans l'ordre
  d'origine : 97 746 mots de passe, fins de ligne Unix.
- **Chargement** : `compose.yaml` monte ce dossier dans `/opt/keycloak/data/password-blacklists`, où Keycloak cherche ses
  listes. Une autre installation de Keycloak (celle de la production) doit l'y mettre aussi, avant d'importer le realm.
