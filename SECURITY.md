# Sécurité

## Signaler une vulnérabilité

Utiliser le [signalement privé GitHub](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/security/advisories/new).
Indiquer la version, le composant, un scénario reproductible et l’impact attendu.
Ne pas joindre de modèle client, chemin privé ou jeton sans les anonymiser.
Ne pas publier un exploit dans une issue publique.

## Frontières de confiance

Code Mode exécute du code C# arbitraire dans le processus Revit, avec les droits
de l’utilisateur Windows. Il faut le traiter comme un accès complet à la session.

- **Pipe local.** Le pipe `AstraRevitBridge-2027-PID` utilise `CurrentUserOnly` :
  il sépare les comptes Windows, mais **tout processus exécuté sous le même compte
  peut se connecter et faire exécuter un script** dans Revit, sans passer par
  `Dreamsign.Revit.Mcp.exe` ni par l’assistant. Le complément n’authentifie pas
  l’appelant. N’utiliser que des assistants, extensions et programmes de confiance
  dans cette session.
- **Portée.** Depuis la 0.9.0, un script lit **tous les documents ouverts de la
  session Revit ciblée** (`Docs`, `DocByTitle`) et peut ouvrir en arrière-plan
  tout fichier `.rvt` ou `.rfa` accessible au compte Windows (`Open`). En
  `--preview`/`--apply`, il peut **modifier tous les documents ouverts dans
  l’interface de cette session Revit**, pas seulement le document actif. Les
  fichiers ouverts par `Open` restent en lecture seule et ne sont jamais
  enregistrés. Le choix de l’instance Revit et la vérification du document actif
  restent inchangés ; aucun fichier n’est enregistré par Code Mode.
- **Mode lecture.** `run` sans option exécute le script dans un groupe de
  transactions toujours annulé sur le document actif et sur chaque autre document
  modifiable de la session ; les documents ouverts par `Open` sont fermés sans
  enregistrer. Toute modification de l’un d’eux est annulée et refusée
  (`WRITE_IN_READ_MODE`). Il n’isole rien d’autre : un script peut lire et écrire
  des fichiers ou accéder au réseau. Un document que l’hôte n’a pas pu protéger
  (par exemple créé pendant le script par l’API Revit) n’est pas restauré ; sa
  modification est signalée par `FOREIGN_DOCUMENT_CHANGED` avec
  `changes_applied: true`.
- **API refusées.** La liste `ScriptPolicy.DeniedSymbols` (dialogues, enregistrement,
  ouverture ou fermeture directe de documents — `Open` est la seule ouverture prévue —, `PostCommand`, `Process`, `Thread.Sleep`…)
  est vérifiée à la compilation. Elle évite des erreurs courantes ; elle se
  contourne par réflexion ou par des API équivalentes et n’est pas une sandbox.
- **Délai coopératif.** La limite de 90 s est vérifiée par des appels insérés
  dans les boucles, méthodes et lambdas du script. Un appel bloquant dans une API
  .NET ou Revit n’est pas interrompu : Revit reste occupé et le client renvoie
  `TIMEOUT_OUTCOME_UNKNOWN`. L’état du modèle doit alors être relu.
- **Ciblage.** Le document actif est vérifié par titre et chemin complet ; les
  écritures passent par un plan lié au hachage du script, au jeton et à la
  révision du document actif, à la vue active et à la révision de chaque document
  ouvert de la session. Revit ne valide pas plusieurs documents dans une seule transaction :
  un échec en cours d’application est signalé par `PARTIAL_APPLY`. Ces contrôles limitent les erreurs de cible et les rejeux ; ils ne
  garantissent pas la pertinence d’un script écrit par l’assistant. Relire le
  résultat de `--preview` avant `--apply`.

## Données et installation

La cible autorisée, les journaux du complément et les sauvegardes sont locaux et
propres à chaque utilisateur. Les journaux contiennent des noms d’opérations et
des codes d’erreur, pas le texte des scripts ni leur sortie.

L’installateur commun exige les droits administrateur ; l’utilisation habituelle
ne doit pas les exiger. Les binaires distribués ne sont pas encore signés.
Vérifier leur provenance et leur empreinte SHA-256 dans la release.

Les dépendances sont verrouillées et auditées en CI. Aucune prise en charge
de toutes les versions historiques n’est garantie ; consulter les notes de
release avant une mise à jour ou un retour arrière.
