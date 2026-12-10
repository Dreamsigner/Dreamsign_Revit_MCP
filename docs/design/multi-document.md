# Conception : Code Mode multidocument (0.9.0)

Statut : validée ; phase 1 implémentée sur `feature/multi-document` (0.9.0, non publiée).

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
2. [ ] **Écriture multidocument** : preview/apply par document, copie A → B.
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
