# Dreamsign Revit Code Mode — design

Date : 28 novembre 2026. Statut : proposition, à approuver avant planification.

## Intention

Dreamsign Revit MCP expose aujourd'hui 24 outils MCP. L'assistant appelle un outil,
reçoit le résultat complet, puis décide de l'appel suivant. Deux coûts en découlent :

- **Coût fixe** : les définitions d'outils sont chargées à chaque tour. Mesure sur
  `tool-catalog.json` en JSON compact (≈ 4 caractères par token) : environ 1 900 tokens
  pour `inspection`, 4 300 pour `workflow`, 15 000 pour le catalogue complet.
- **Coût par opération** : chaque résultat traverse la conversation. Lister 500 éléments
  pour en retenir 3 fait payer les 500 ; une tâche en 10 étapes fait 10 allers-retours.

Le second coût domine dans un vrai travail. Dreamsign Revit Code Mode remplace l'appel
d'outils par des **scripts C# exécutés dans Revit** et lancés depuis la ligne de
commande. L'assistant écrit un script, le complément l'exécute et ne renvoie que ce
que le script imprime. Le filtrage, les boucles et les enchaînements se font dans
Revit, pas dans la conversation.

**Principe d'interaction (décision du propriétaire)** : le propriétaire parle seulement
à l'assistant, et l'assistant pilote Revit. Personne n'interagit dans Revit pendant le
travail : aucune boîte de dialogue, aucun avertissement affiché, aucune confirmation
dans Revit. Tous les comptes rendus (résultats, avertissements, erreurs) reviennent à
l'assistant par la ligne de commande. Seule exception : un indicateur d'état visible
dans Revit (voir plus bas), en lecture seule.

Le propriétaire ne tient pas à MCP en soi. Il veut deux choses : réduire fortement la
consommation de tokens, et disposer d'un outil de travail réel sur ses modèles.

## Objectifs

1. Exécuter un script C# dans Revit depuis un terminal, contre le document autorisé.
2. Zéro définition d'outil chargée en permanence : un guide court (*skill*), lu
   seulement quand on travaille sur Revit.
3. Lecture : sortie compacte, plafonnée, choisie par le script.
4. Écriture : simulation puis application, avec les garanties actuelles (identité du
   document, transaction, retour arrière, aucune relance automatique).
5. Accès complet à l'API Revit dans le script, plus une petite couche d'aides Dreamsign.
6. Mesurer le gain : même scénario en MCP et en Code Mode, tokens comptés.

## Hors objectifs

- Supprimer le serveur MCP. Il reste disponible en 0.7 ; son retrait éventuel est une
  décision ultérieure.
- Bac à sable étanche. .NET 10 n'en fournit pas : un script peut contourner tout filtre
  par réflexion. La protection repose sur la portée (utilisateur courant, document
  autorisé), la transaction et le point de contrôle simulation → application.
- Prise en charge d'autres versions de Revit que 2027, ou des modèles cloud.
- Modifier la charte graphique du panneau.

## Anti-objectifs (échec même si « ça marche »)

- Un script modifie un autre modèle que la cible autorisée.
- Une écriture est rejouée automatiquement après `TIMEOUT_OUTCOME_UNKNOWN`.
- Une écriture est validée sans simulation préalable du même script sur la même révision.
- Un script fige Revit au-delà du délai sans qu'on puisse savoir si la modification a eu lieu.
- La sortie d'un script inonde la conversation (absence de plafond).

## Contraintes reprises de l'existant

- Server et Contracts ne dépendent ni de Revit ni de Desktop ; les appels à l'API Revit
  restent dans le gestionnaire `ExternalEvent` du complément (`Bridge.cs`).
- Pipe nommé limité à l'utilisateur courant ; requête ≤ 256 KiB, réponse ≤ 1 MiB.
- Délais actuels : le complément abandonne une tâche non démarrée après 25 s, attend
  30 s ; le client attend 35 s.
- Jeton de document (`document_token`), révision, plans valables 5 minutes et à usage
  unique (`CoreFeatures.cs`).
- Préfixe `Dreamsign_MCP_` pour les éléments et fichiers de test ; tests natifs sur
  modèle dédié uniquement, avec autorisation explicite.
- Les DLL Autodesk ne sont pas distribuées.

## Approches envisagées

| Approche | Coût fixe | Coût par opération | Puissance | Sécurité |
|---|---|---|---|---|
| A. MCP réduit à `search_api` + `run_script` (JavaScript, Jint) | ~1–2 k tokens | faible | limitée à l'API exposée | bonne |
| B. Ligne de commande + SDK généré sur les 24 opérations | 0 | moyen : filtrage hors Revit, une traversée du pipe par opération | limitée aux 24 opérations | bonne |
| C. C# brut dans Revit, sans garde-fous | dépend de l'hôte | très faible | totale | mauvaise |
| **D. Ligne de commande + scripts C# encadrés dans Revit** | **0** | **très faible** | **totale** | **bonne, sous les limites ci-dessus** |

**Choix du propriétaire : D.** B et A restent possibles plus tard, car ils
réutiliseraient le même exécuteur.

## Conception

### Vue d'ensemble

```text
Assistant --écrit--> script.csx
Assistant --terminal--> dreamsign run script.csx
   Server (CLI) --pipe nommé--> complément Revit
        compilation Roslyn (hors thread Revit)
        exécution (ExternalEvent, thread Revit)
   <-- sortie compacte JSON (plafonnée)
```

### Ligne de commande

Nouvelles commandes de `Dreamsign.Revit.Mcp.exe`, sans toucher aux commandes existantes :

| Commande | Rôle |
|---|---|
| `run FILE.csx [--max-output N]` | Exécute un script en lecture. Refus si le script tente de modifier le document. |
| `run FILE.csx --preview` | Exécute le script dans une transaction, résume les changements, annule. Renvoie un `plan_id`. |
| `run FILE.csx --apply PLAN_ID` | Ré-exécute le même script (même empreinte SHA-256), sur la même révision, et valide. |
| `call OPERATION [--json ARGS]` | Appelle une des opérations existantes, via `BridgeRuntime` (même validation). |
| `api [MOT]` | Imprime les signatures des aides Dreamsign correspondant à `MOT`. |
| `status` | Cible autorisée, Revit joignable, révision, jeton : l'équivalent compact de `doctor`. |

Toutes les sorties sont du JSON sur une ligne, avec un code de sortie non nul en cas
d'échec. La sortie par défaut est plafonnée à 8 000 caractères ; au-delà, elle est
tronquée avec `truncated: true` et le détail écrit dans un rapport local, comme
`detail_report` aujourd'hui.

### Exécution dans le complément

- Nouvelle opération de pipe `run_script`, déclarée dans le catalogue partagé, avec
  pour arguments `source`, `mode` (`read`, `preview` ou `apply`), `plan_id`,
  `document_token` et `max_output`. Elle n'est pas publiée dans les profils MCP en 0.7.
- **Compilation** avec `Microsoft.CodeAnalysis.CSharp.Scripting`, sur le thread du pipe,
  avant de lever l'`ExternalEvent`. Les erreurs de compilation reviennent sans toucher
  au document. Cache des scripts compilés par empreinte SHA-256.
- **Exécution** sur le thread Revit, dans le gestionnaire existant. Variables globales
  du script : `Doc` (`Document`), `UiDoc` (`UIDocument`), `Out` (collecte de sortie)
  et les aides Dreamsign (ci-dessous). La valeur de retour du script est ajoutée à la sortie.
- **Lecture** : le script s'exécute dans un `TransactionGroup` toujours annulé. Un
  script qui valide une transaction en mode lecture voit ses changements annulés et
  échoue (`WRITE_IN_READ_MODE`). `DocumentChanged` ne se déclenche qu'après validation :
  sans ce groupe, le modèle serait déjà modifié au moment de l'échec.
- **Simulation** : `TransactionGroup` ouvert par le complément, le script crée ses
  transactions librement, puis le groupe est annulé (`RollBack`). Le résumé
  liste le nombre d'éléments créés, modifiés et supprimés, avec un échantillon d'identifiants
  (via `DocumentChanged`), plus la sortie du script. Le plan enregistre l'empreinte du
  script, le jeton, la révision et la vue active ; il expire après 5 minutes et ne sert
  qu'une fois, comme les plans actuels.
- **Application** : mêmes vérifications que `apply_plan` (empreinte, jeton, révision),
  puis exécution dans un `TransactionGroup` assimilé (`Assimilate`). Comparaison avec
  la simulation, stricte : même nombre d'éléments créés, mêmes identifiants modifiés et
  supprimés parmi les éléments préexistants. Les identifiants créés ne sont pas comparés,
  car ils changent d'une exécution à l'autre. En cas d'écart, le groupe est annulé et
  l'échec signalé (`PREVIEW_MISMATCH`). Mieux vaut un refus de trop qu'une écriture non prévue.
- **Échecs et avertissements Revit** : pendant tout le script, un gestionnaire global
  (`Application.FailuresProcessing`) remplace le `FailureGuard` par transaction, car le
  script ouvre ses propres transactions. Les avertissements ne sont jamais affichés dans
  Revit : ils sont acceptés et transmis à l'assistant dans la sortie, par exemple une
  marque en double. Les erreurs annulent le groupe et sont transmises de la même façon.
  Aucune boîte de dialogue ne doit s'ouvrir ni bloquer le thread Revit.
- **Délais propres à `run_script`** : le client attend 120 s, le complément accorde
  90 s d'exécution et un budget de compilation de 20 s. Les aides vérifient un délai
  coopératif ; à son dépassement, elles lèvent une exception, le groupe est annulé et le
  résultat est connu (`SCRIPT_TIMEOUT`, `changes_applied: false`). Seul un script bloqué
  hors des aides peut produire `TIMEOUT_OUTCOME_UNKNOWN` : on relit alors l'état du
  modèle, sans relancer. Les délais des 24 opérations existantes ne changent pas.
- **Autres documents ouverts** : un script peut techniquement atteindre
  `Doc.Application.Documents`, et le groupe de transactions ne couvre que la cible.
  Pendant l'exécution, `DocumentChanged` est observé sur tous les documents. Un changement
  hors cible fait échouer le script (`FOREIGN_DOCUMENT_CHANGED`), avec la liste des
  documents touchés et un avertissement explicite. C'est une détection après coup, pas
  une prévention. Le guide interdit ces accès, et aucune analyse du code source n'est
  ajoutée, car elle se contourne trop facilement.

### Indicateur d'état dans Revit

Seul élément visible dans Revit pendant le travail, sans aucune action demandée.
Il affiche :
- la connexion : complément prêt, cible autorisée ;
- l'activité : script en cours, avec mode et durée ;
- le dernier résultat : réussi, annulé ou en échec, avec l'heure.

Il est non modal et ne bloque jamais les appels, contrairement au panneau de
configuration actuel, qui doit être fermé. Sa forme est laissée au constructeur
(panneau ancrable ou zone du ruban), dans la charte rouge, noir et blanc existante.
Le panneau de configuration reste réservé au choix du projet et à l'installation.

### Aides Dreamsign (surface minimale)

Couche fine au-dessus de l'API Revit, pour raccourcir les scripts et les sorties :

- Unités : `M(double)` (mètres vers unités internes), `ToM(double)` et `ToM2(double)`.
- Requêtes : `Elements<T>()`, `OfCategory(BuiltInCategory)`, `ById(long)`.
- Sortie : `Out.Row(...)`, `Out.Table(...)`, `Out.Count(...)` ; sérialisation compacte
  des éléments (`id`, `name`, `category`, mesures en mètres), reprise de `Describe`.
- Identité de test : `TestName(string)` ajoute le préfixe `Dreamsign_MCP_`.

`dreamsign api` imprime uniquement ces signatures. L'API Revit elle-même n'est pas
documentée par l'outil.

### Guide pour l'assistant

Un fichier `SKILL.md` d'environ 1 500 tokens : commandes, cycle simulation → application,
règles (jamais de relance après un délai inconnu, sorties courtes), deux exemples. Il est
livré avec l'installation et copié dans le dossier de *skills* de l'assistant sur demande.

### Mesure du gain

Scénario de référence sur un modèle de test `Dreamsign_MCP_` : « lister les fenêtres
sans marque du niveau 2, puis poser les marques ». Exécution en MCP (profil `workflow`)
puis en Code Mode ; on compare les tokens d'entrée et de sortie rapportés par l'assistant.
Critère de succès : au moins 5 fois moins de tokens en Code Mode sur ce scénario. Le
seuil se fonde sur une estimation, à confirmer par la mesure. La mesure se fait dans
Claude Code, avec le décompte de session, deux sessions neuves et le même modèle.
Elle a lieu dès que le mode lecture fonctionne : c'est un point de décision précoce pour
le propriétaire, pas un blocage de publication en fin de projet.

### Tests

- Hors Revit : analyse de la ligne de commande, plafond et troncature de la sortie,
  calcul et vérification de l'empreinte, règles des plans (expiration, usage unique,
  révision), transmission via un transport factice.
- Frontières : Contracts et Server toujours sans dépendance à Revit ni à Roslyn
  côté Server (contrôle existant étendu).
- Natifs, sur autorisation explicite et modèle dédié : lecture, simulation sans
  changement résiduel, application, refus d'une écriture en mode lecture, refus d'une
  application sur une révision modifiée.

### Version

Publication prévue en 0.7.0, sous le nom « Dreamsign Revit Code Mode ». Les identifiants
historiques (exécutable `Dreamsign.Revit.Mcp.exe`, préfixe de pipe, identifiants du
complément, espaces de noms, nom du serveur MCP) restent inchangés pour la
compatibilité.

## Décisions du propriétaire

- Approche D.
- MCP n'est pas une fin en soi : le produit peut évoluer de « Dreamsign MCP » vers
  « Dreamsign Revit Code Mode » (nom retenu le 28 novembre 2026).
- Aucune interaction dans Revit : le propriétaire parle à l'assistant, l'assistant
  pilote Revit ; seul un indicateur d'état reste visible.

## Choix laissés au constructeur, ou faits ici comme proposition

- **Confirmation dans la conversation** (découle du principe d'interaction) :
  l'assistant montre la simulation au propriétaire et n'applique qu'après son accord.
- Nom de commande : alias `dreamsign.cmd` à côté de l'exécutable, ou exécutable inchangé.
- Plafond exact de sortie, format des tableaux, emplacement d'installation du `SKILL.md`.
- Isolation des dépendances Roslyn dans Revit (voir risques).

Propositions faites après relecture, à valider par le propriétaire : mode lecture dans
un groupe toujours annulé ; avertissements jamais affichés dans Revit, transmis à
l'assistant, erreurs bloquantes ;
comparaison stricte simulation/application ; délais propres à `run_script` (120 s/90 s) ;
détection après coup des changements sur d'autres documents ; mesure des tokens comme
point de décision précoce ; repli Roslyn par contexte de chargement ou par exécutable de
compilation séparé.

## Risques à lever tôt

1. **Conflit d'assemblies Roslyn** : Revit 2027 ou un autre complément peut déjà charger
   une version de `Microsoft.CodeAnalysis`. Vérifier le mécanisme d'isolation des
   dépendances du complément avant tout autre travail (prototype jetable). Solutions de
   repli acceptées, dans l'ordre :
   - un `AssemblyLoadContext` dédié dans le complément ;
   - un petit exécutable de compilation séparé (nouveau composant, ni Server ni
     Contracts), qui produit une assembly chargée ensuite par le complément.

   Le contrôle des frontières entre projets est étendu en conséquence.
2. **Temps de compilation à froid** (plusieurs secondes) : compiler hors du thread Revit
   et garder le cache.
3. **Effets de bord hors document** pendant la simulation (fichiers, réseau) : la
   simulation exécute vraiment le script. À documenter dans le guide ; non bloqué techniquement.
4. **Taille d'installation** : Roslyn ajoute plusieurs Mo au complément.
