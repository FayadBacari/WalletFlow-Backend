// Thème WalletFlow de Keycloak (SS §2) : met chaque mot de passe sous sa forme Unicode composée (NFC) avant l'envoi d'un
// formulaire, sur toutes les pages de Keycloak. Un « é » tapé ou collé sous sa forme décomposée (« e » suivi de l'accent) donne
// ainsi le même mot de passe que sous sa forme composée, à l'inscription comme à la connexion : Keycloak compare les mots de
// passe tels qu'il les reçoit. Les champs sont reconnus aussi quand le bouton « afficher » les a changés en texte. L'API fait de
// même pour le lien du support.
(function () {
  var PASSWORD_FIELDS = 'input[type="password"], input[autocomplete="current-password"], input[autocomplete="new-password"]';

  // Met en NFC les mots de passe du formulaire qui part, avant que le navigateur ne l'envoie.
  function normalizePasswords(event) {
    var form = event.target;
    if (!(form instanceof HTMLFormElement)) {
      return;
    }

    form.querySelectorAll(PASSWORD_FIELDS).forEach(function (field) {
      field.value = field.value.normalize("NFC");
    });
  }

  document.addEventListener("submit", normalizePasswords, true);
})();
