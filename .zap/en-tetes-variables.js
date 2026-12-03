// Script d'OWASP ZAP (type httpsender), chargé par .zap/hook.py : pose sur chaque requête de ZAP les deux en-têtes qui changent
// pendant l'attaque.
// - Authorization : le jeton d'accès de Keycloak du compte d'administrateur de l'attaque, relu à chaque requête dans le fichier
//   que .zap/compte-admin.py renouvelle chaque minute. Un jeton ne vit que 5 minutes : un jeton fixe aurait laissé la fin de
//   l'attaque sans connexion, et donc arrêtée aux refus. Si le fichier ne se lit pas, le dernier jeton lu sert encore.
// - X-Forwarded-For : une adresse IP tirée au hasard dans 10.0.0.0/8. L'API croit cet en-tête quand il vient de l'adresse
//   locale, comme de son reverse proxy : l'attaque vient donc de milliers d'adresses, et les limites de débit par adresse ne
//   l'arrêtent plus. Sans cela, plus de la moitié des requêtes de l'attaque recevaient 429. Les limites par utilisateur restent,
//   et chaque limite garde ses propres tests.

var Files = Java.type("java.nio.file.Files");
var Paths = Java.type("java.nio.file.Paths");
var TOKEN_FILE = Paths.get("/zap/wrk/jeton");
var lastToken = "";

// Relit le jeton du fichier, ou garde le dernier lu.
function currentToken() {
  try {
    lastToken = String(Files.readString(TOKEN_FILE)).trim();
  } catch (error) {
    // Le fichier est remplacé d'un coup : une lecture ratée est rare, et la suivante prendra le nouveau jeton.
  }
  return lastToken;
}

// Tire une adresse au hasard dans 10.0.0.0/8.
function randomAddress() {
  return "10." + randomByte(0) + "." + randomByte(0) + "." + randomByte(1);
}

// Tire un nombre entier entre ce minimum et 254.
function randomByte(minimum) {
  return minimum + Math.floor(Math.random() * (255 - minimum));
}

// Appelé par ZAP avant l'envoi de chaque requête.
function sendingRequest(msg, initiator, helper) {
  var header = msg.getRequestHeader();
  header.setHeader("Authorization", "Bearer " + currentToken());
  header.setHeader("X-Forwarded-For", randomAddress());
}

// Appelé par ZAP à chaque réponse : rien à faire.
function responseReceived(msg, initiator, helper) {
}
