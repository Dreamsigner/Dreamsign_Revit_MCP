# Conception : Code Mode multidocument (0.9.0)

Statut : validée ; phases 1 et 2 implémentées sur `feature/multi-document` (0.9.0, non publiée).
La phase 2 attend son test natif.

## Besoin

Un même script doit pouvoir travailler sur plusieurs documents Revit :

- copier des éléments d'un projet A vers un projet B ouverts dans la même session ;
- ouvrir une famille chargée dans le projet, la modifier et la recharger ;
- créer une famille depuis un gabarit, l'enregistrer puis la charger dans le projet ;
- ouvrir un `.rvt` ou un `.rfa` depuis le disque et y travailler.

La branche `wip/multi-document` (0.7) ne répond pas à ce besoin : elle choisit
un seul document actif dans une liste cochée. Elle n'est pas fusionnée ; seule
la comparaison titre + chemin (`BridgeTarget.MatchesDocument`) est reprise.

## Décisions du propriétaire

| Sujet | Décision |
|---|---|
| Autorisation | Tous les documents ouverts dans la session Revit ciblée, sans case à cocher |
| Ouverture | Le script peut ouvrir un `.rvt`/`.rfa` depuis le disque et éditer une famille d'un projet |
| Enregistrement | Racine principale `J:\Projet\Autodesk\Revit\` (familles dans `RFA\`) |
| Repli | Si `J:` est absent : `D:\Temporary Revit Works\<nom du projet>\`, créé à la demande |
| Enregistrement et écrasement | Toujours soumis à la validation explicite de l'utilisateur, fichier par fichier |
| Rechargement d'une famille | Famille sans fichier sur le disque (`PathName` vide) : rechargement seul, jamais d'enregistrement. Famille déjà enregistrée sur le disque : enregistrement proposé, validé par l'utilisateur, puis rechargement |

## Validation des enregistrements

- `--preview` liste dans `planned_saves` chaque fichier : chemin, `new` ou
  `overwrite`, document d'origine.
- `--apply` refuse tout enregistrement non validé. L'assistant présente
  `planned_saves` à l'utilisateur, attend sa réponse, puis relance avec
  `--allow-save CHEMIN` pour chaque fichier accepté ; les autres ne sont pas
  écrits et le reste du plan s'applique.
- Le skill l'impose à l'assistant : ne jamais passer `--allow-save` sans
  réponse explicite de l'utilisateur dans la conversation.

## Surface de script

`Doc` reste le document actif. Ajouts :

| Membre | Rôle |
|---|---|
| `Docs` | Documents ouverts de la session (lecture et écriture) |
| `DocByTitle(title)` | Document ouvert par titre, erreur explicite sinon |
| `Open(path)` | Ouvre un `.rvt`/`.rfa` en arrière-plan ; fermé en fin de script ; enregistré seulement si l'utilisateur l'a validé |
| `EditFamily(family)` | Ouvre le document d'une famille chargée dans `Doc` |
| `NewFamily(templatePath)` | Nouveau document de famille depuis un gabarit `.rft` |
| `Save(doc)` / `SaveAs(doc, relativePath)` | Demande d'enregistrement (écrasement ou nouveau fichier) sous la racine ; exécutée seulement si validée, refusée hors racine. Jamais pour un document ouvert dans l'interface |
| `LoadFamily(familyDoc, targetDoc)` | Charge ou recharge la famille dans le projet (écrase les paramètres) |
| `SaveRoot` | Racine d'enregistrement résolue (J: ou repli D:) |

La copie entre projets utilise l'API standard
`ElementTransformUtils.CopyElements(source, ids, cible, transform, options)`.
`CreateMassSurface` est réécrit sur `NewFamily` + `LoadFamily`.

## Prévisualisation et application

- **Preview** : chaque document modifié est encadré par un `TransactionGroup`
  annulé à la fin. Les documents ouverts par le script sont fermés sans
  enregistrer. Aucun fichier n'est écrit : les enregistrements sont seulement listés dans `planned_saves`.
- **Apply** : rejoue le même script. Les effets sont comparés **document par
  document** (créés, modifiés, supprimés). Toute divergence annule tout.
- **Rapport** : `changes` devient une liste par document (titre, chemin,
  compteurs, identifiants) et `saved_files` liste les fichiers enregistrés.
- **Plan** : lié au script et à l'ensemble des documents touchés avec leurs
  révisions. Il reste à usage unique avec une durée de vie de cinq minutes.
- Les documents ouverts dans l'interface ne sont jamais enregistrés par le script :
  l'enregistrement du projet reste une action de l'utilisateur.

## Garde-fous modifiés

- Retirés de la liste DS0001 : accès à `Application.Documents`, `OpenDocumentFile`,
  `Document.Close` des seuls documents ouverts par le script.
- Maintenus : `Save`/`SaveAs` directs (passer par `Save`/`SaveAs` du Code Mode), synchronisation
  avec le central, `PostCommand`, sélections interactives, processus, dialogues.
- `FOREIGN_DOCUMENT_CHANGED` disparaît ; il est remplacé par le rapport par document.

## Frontière de confiance

La portée passe d'un document à la session Revit entière et à l'écriture de
fichiers sous la racine d'enregistrement. SECURITY.md doit le dire. Le choix de
l'instance Revit (si plusieurs sont ouvertes) reste fait dans le panneau.

## Phases

1. [x] **Lecture multidocument** : `Docs`, `DocByTitle`, `Open` en lecture ; `status`
   liste les documents ouverts. Test natif : lire deux projets ouverts.
2. [x] **Écriture multidocument** : preview/apply par document, copie A → B.
   Test natif : copier un mur d'un projet de test vers un autre.
3. [ ] **Familles** : `EditFamily`, `NewFamily`, `Save`/`SaveAs`, `LoadFamily`, validation `--allow-save`, racine
   J:/repli D:. Test natif : créer une famille depuis un gabarit, l'enregistrer
   dans le repli et la charger.

Chaque phase est livrée avec tests hors Revit, test natif, doc et skill à jour.

## Phase 1 : réalisation et écarts

- `Docs` exclut les modèles liés (accessibles par `RevitLinkInstance.GetLinkDocument()`).
- `DocByTitle` compare le titre exact, tel que `status` le donne.
- `Open` n’accepte que `.rvt` et `.rfa` existants ; un fichier partagé est ouvert
  détaché du central (`DetachAndPreserveWorksets`) car il n’est jamais enregistré.
- `OpenDocumentFile` et `Document.Close` **restent refusés** (DS0001) : `Open` est la
  seule ouverture, ce qui garantit la fermeture. `Application.Documents` reste lisible.
- Lecture seule pour les autres documents dans tous les modes : chaque document
  modifiable de la session est encadré par un `TransactionGroup` toujours annulé.
  `FOREIGN_DOCUMENT_CHANGED` est conservé jusqu’à la phase 2, avec `changes_applied: false`
  quand l’écriture a été annulée ; il reste non annulable pour un document créé pendant
  le script par l’API (`NewFamilyDocument`, `EditFamily`), non encore pris en charge.
- `MinimumBridgeVersion` passe à 0.9.0. Sélection de l’instance et contrôle du
  document actif inchangés.

## Phase 2 : réalisation et écarts

- Chaque document modifiable de l’interface (actif compris) est encadré par un
  `TransactionGroup`. `read` et `--preview` les annulent tous. `--apply` ne valide
  rien si un document diffère de l’aperçu (`PREVIEW_MISMATCH`).
- Effets par document (`ScriptChangeSet`, clé = jeton de document du complément) :
  même ensemble de documents modifiés, puis, pour chacun, la règle existante
  (créations comptées, modifications et suppressions comparées par identifiants,
  entrées des helpers dans l’ordre). Un document sans effet net n’est pas compté.
- Le plan reste lié au script, au jeton et à la révision du document actif et à la
  vue active ; il est aussi lié à l’ensemble des documents ouverts de la session
  (sans les liens) et à la révision de chacun, relevés avant l’exécution du script.
  Un document de la liste fermé, un nouveau document ouvert ou une révision
  différente donne `PLAN_STALE` : toute modification d’un document ouvert entre
  l’aperçu et l’application impose un nouvel aperçu. Les documents ouverts par
  `Open` pendant le script n’en font pas partie, puisqu’ils sont refermés.
- La révision d’un document augmente à chaque événement `DocumentChanged` hors
  script : toute transaction validée, annulée ou rétablie, y compris par un autre
  complément ou par une commande Revit qui crée une transaction implicite.
- Seuls les changements d’éléments (créés, modifiés, supprimés) sont suivis et
  garantis par la comparaison. Un changement sans élément (réglages du document,
  unités…) n’est pas garanti quand le script modifie plusieurs documents : le
  faire dans un script séparé qui ne modifie que le document actif.
- Pendant un script, le complément ignore les événements de modification de tous
  les documents ; il incrémente ensuite lui-même la révision de chaque document
  validé (ou à l’issue inconnue), de chaque document non encadré modifié et, après
  `ROLLBACK_FAILED`, de tous les documents encadrés.
- Ordre d’assimilation : les autres documents d’abord, par titre puis chemin (ordinal), puis
  le document actif. Le groupe du document actif n’est assimilé que s’il a des
  effets, ou si aucun document n’en a (comportement antérieur conservé).
- `PARTIAL_APPLY` : un document n’a pas été validé après qu’un autre l’a été.
  `changes_applied: true`, `documents` donne `{document, path, status}` avec
  `committed`, `rolled_back` ou `unknown` (et `outcome_unknown: true` si un statut
  est inconnu), limitée à 20 entrées (`documents_total` au-delà), et
  `documents_not_closed` si un document ouvert par `Open` n’a pas pu être fermé.
  Un échec dès le premier document reste `SCRIPT_ERROR`.
- `ROLLBACK_FAILED` : toutes les annulations sont tentées même si l’une échoue,
  et les messages de l’actif et des autres documents sont conservés. Si des
  groupes ont été assimilés ou n’ont pas pu être annulés, `documents` donne leur
  statut : un groupe dont l’annulation n’est pas confirmée passe à `unknown`
  (document actif compris) ; les documents non encadrés modifiés passent alors
  dans `foreign_documents`.
- `DOCUMENT_NOT_CLOSED` après une application validée : le message et
  `changes_applied: true` disent que les changements ont été validés.
- `OPENED_DOCUMENT_CHANGED` : les documents ouverts par `Open` restent en lecture
  seule jusqu’à la phase 3 ; leurs modifications sont perdues à la fermeture et
  toutes les autres sont annulées. En mode lecture, le code reste `WRITE_IN_READ_MODE`.
- `FOREIGN_DOCUMENT_CHANGED` ne subsiste que pour un document non encadré (groupe
  refusé, ou document créé pendant le script par l’API, comme `NewFamilyDocument`
  ou `EditFamily`), avec `changes_applied: true`. Les documents temporaires de
  `CreateMassSurface` restent ignorés.
- Garde-fous inchangés : document et vue actifs identiques en fin de script,
  aucune transaction ouverte dans un document encadré, `Save`/`SaveAs`,
  `OpenDocumentFile` et `Document.Close` refusés (DS0001).
  `ElementTransformUtils.CopyElements` et `CopyPasteOptions` sont autorisés.
- Pas de helper de copie : le skill documente `CopyElements` avec un
  `IDuplicateTypeNamesHandler` qui renvoie `UseDestinationTypes`.
- `changes` devient une liste ; `tool-catalog.json` et `code-mode-api.txt` ne
  décrivent pas la réponse et restent inchangés. `MinimumBridgeVersion` reste
  0.9.0 : un complément 0.9.0 de la phase 1 répond encore avec l’ancien format.
