# Développement

Les commandes de restauration, de tests hors Revit et de formatage sont dans
[CONTRIBUTING.md](../CONTRIBUTING.md). Les responsabilités des projets et le
chemin d’une requête sont décrits dans [ARCHITECTURE.md](../ARCHITECTURE.md).

## Compiler le complément

```text
dotnet restore src/Dreamsign.Revit/Dreamsign.Revit.csproj --locked-mode
dotnet build src/Dreamsign.Revit -c Release --no-restore
```

Le projet cherche Revit 2027 dans Program Files. Pour un autre emplacement,
ajouter `-p:RevitDirectory=CHEMIN_ABSOLU`. Les DLL Autodesk ne sont pas copiées
dans la distribution. La ligne de commande et les tests hors Revit restent
indépendants de cette installation.

Le complément référence `Dreamsign.Scripting`, seul projet qui dépend de Roslyn
(`Microsoft.CodeAnalysis.CSharp.Scripting`) ; `ArchitectureTests` vérifie que
Server et Contracts n’en dépendent pas. La compilation copie `Dreamsign.Scripting.dll`
et les quatre `Microsoft.CodeAnalysis*.dll` dans
`src/Dreamsign.Revit/bin/Release/net10.0-windows`. Pour préparer la distribution :

```text
dotnet publish src/Dreamsign.Server -c Release --no-restore -p:IncludeRevitAddin=true -o DOSSIER
```

Le dossier `addin` produit contient ces DLL ; `install` refuse un dossier qui ne
les contient pas.

## Dreamsign Revit Code Mode

Le document actif doit être un fichier Revit enregistré (`.rvt`, `.rfa`, `.rte`
ou `.rft`). Le panneau Dreamsign MCP l’autorise avec **Utiliser ce document** ;
la ligne de commande offre la même sélection avec
`configure --document TITRE --path CHEMIN_ABSOLU`. Lorsque Revit crée un document
sans chemin à partir d’un gabarit, l’enregistrer avant de le sélectionner.

`status` vérifie la cible. `run FICHIER.csx` exécute une lecture. Pour modifier
un document, le script ouvre ses transactions Revit sur `Doc` ou sur un autre
document ouvert dans l’interface (`Docs`, `DocByTitle`) et les termine avant de
rendre la main. Choisir des API adaptées au document, par exemple
`Doc.FamilyManager` dans une famille.

```powershell
Dreamsign.Revit.Mcp.exe run modifier.csx --preview
Dreamsign.Revit.Mcp.exe run modifier.csx --apply PLAN_ID
```

Le document actif et chaque autre document modifiable de la session sont
encadrés par un groupe de transactions. `--preview` les annule tous et renvoie
`plan_id` et `changes` : un objet par document modifié (titre, chemin, actif,
nombres d’éléments créés, modifiés ou supprimés, échantillon d’identifiants).
Après examen, `--apply` reprend exactement le même script, avec le même document
actif, la même vue active et les mêmes documents ouverts, chacun à la même
révision : toute modification d’un document ouvert entre l’aperçu et
l’application impose un nouvel aperçu.
Le plan expire après cinq minutes et est consommé dès que le script
d’application est exécuté. Le complément compare, document par document, le
nombre de créations et les ensembles d’identifiants modifiés ou supprimés avant
de valider. Revit n’a pas de transaction multidocument : les autres documents
sont validés d’abord, par titre puis chemin, puis le document actif ; un échec après une
première validation donne `PARTIAL_APPLY`. Les documents ouverts par `Open`
restent en lecture seule (`OPENED_DOCUMENT_CHANGED`). Les deux commandes
s’exécutent sans confirmation dans Revit. L’application valide la modification
en mémoire ; l’enregistrement des fichiers reste une action de l’utilisateur.

Utiliser un script déterministe et autonome. Les directives `#load` et `#r`
sont refusées en écriture. Une annulation de groupe imbriqué rend le suivi des
éléments incertain et fait échouer la simulation ou l’application. Après
`TIMEOUT_OUTCOME_UNKNOWN` ou `ROLLBACK_FAILED`, lire l’état du modèle avant
toute nouvelle écriture.

Le compilateur refuse (`DS0001`) les API listées dans `ScriptPolicy.DeniedSymbols` :
dialogues Revit et Windows, enregistrement, fermeture ou ouverture directe de
documents (le helper `Open` ouvre un fichier et le referme sans l’enregistrer),
`PostCommand`, sélections interactives, `System.Diagnostics.Process` et
`Thread.Sleep`. Ce garde-fou vise les erreurs, pas les scripts malveillants.

### Automatiser une commande interactive

Privilégier l’API Revit. Si une étape exige l’interface, préparer le script
local avant d’ouvrir la commande. Contrôler le document et la vue, calculer les
points de dessin à partir de la vue et de la fenêtre, puis attendre un état
observable de l’outil avant d’envoyer des entrées. Borner cette attente et relire
le résultat par l’API. En cas d’issue incertaine, inspecter le modèle avant toute
nouvelle tentative.

Pour une tâche autorisée, le script préparé à l’avance et les captures isolées
de vérification ou de diagnostic sont couverts par cette autorisation. Si la
seule voie restante consiste à piloter Revit à partir de captures successives,
expliquer pourquoi et attendre l’accord explicite de l’utilisateur.

Un prototype local (Revit 2027.2, 9 décembre 2026) a ouvert **Sous-face du toit**
avec `PostCommand` depuis un complément temporaire, puis tracé et validé une
sous-face de 4 × 3 m confirmée par l’API. Revit a mis environ 51 secondes à ouvrir
l’esquisse et le relais était calibré pour la disposition de cet essai. Code Mode
bloque `PostCommand` ; ce prototype reste expérimental.

### Créer une surface de volume chargeable

Le script prépare une `CurveLoop` fermée et plane dans les coordonnées du
projet, en unités internes Revit, puis appelle le helper hors transaction.
Utiliser un nom de famille inédit et le chemin absolu d’un gabarit de volume
conceptuel `.rft`. Dans une installation française, le gabarit standard
s’appelle `Volume métrique.rft` et se trouve dans le dossier `Volume conceptuel`.

```csharp
var instance = CreateMassSurface("Surface de façade", templatePath, outline);
Out.Row(instance.Id.Value, instance.Symbol.Family.Name);
```

Le helper crée une famille de volume chargeable, place une instance et vérifie
la face dans le projet. Il gère le document de famille et les fichiers
temporaires. L’aperçu annule les écritures dans le projet. Si le contenu du
gabarit change avant l’application, la comparaison échoue et annule les
écritures. L’identifiant à conserver est celui retourné par `--apply`.

### Guide de l’assistant

`skills/dreamsign-revit-code-mode/SKILL.md` est la seule source du guide :
`Dreamsign.Contracts` l’intègre comme ressource. `install-skill` et le bouton
du panneau l’écrivent dans le dossier de compétences de Claude Code ou de Codex
en remplaçant `Dreamsign.Revit.Mcp.exe` par le chemin absolu de l’exécutable
(`SkillInstallationTests`). Pour essayer la commande sans toucher aux dossiers
personnels, passer `--client Claude --skills-dir DOSSIER_ABSOLU_TEMPORAIRE`.

## Tests natifs

Les tests hors Revit couvrent la compilation des scripts, le plafond de sortie,
la ligne de commande et le protocole (`ScriptingTests`, `CodeModeCommandTests`,
`RuntimeTests`, `TransportTests`). L’exécution dans Revit exige une vérification
native autorisée.

Utiliser exclusivement un document enregistré préfixé `Dreamsign_MCP_`, avec le
complément de la même version chargé. Configurer une cible et un dossier d’état
réservés au test :

```text
Dreamsign.Revit.Mcp.exe configure --document TITRE --path CHEMIN_ABSOLU_RVT --pid PID --data-dir DOSSIER_TEST
```

Dans le terminal de test, définir `DREAMSIGN_RUN_REVIT_TESTS=1` et
`DREAMSIGN_REVIT_TEST_DATA_DIR` vers ce dossier. Définir aussi
`DREAMSIGN_REVIT_MASS_TEMPLATE` avec le chemin absolu d’un gabarit de volume
conceptuel pour l’aperçu de la surface, puis exécuter :

```text
dotnet test tests/Dreamsign.Tests/Dreamsign.Tests.csproj -c Release --filter FullyQualifiedName~LiveRevitTests
```

Pour la lecture multidocument, `CodeModeReadsEveryOpenDocumentOfTheSession`
compare les documents de `status` à ceux de `Docs`. Ouvrir un second projet
de test dans la même session pour couvrir deux documents. Définir
`DREAMSIGN_REVIT_OPEN_FILE` avec le chemin absolu d’un autre
`Dreamsign_MCP_*.rvt` enregistré et **fermé** dans Revit pour vérifier qu’`Open`
le lit, le referme, et qu’une écriture dans ce fichier en mode lecture échoue
avec `WRITE_IN_READ_MODE`.

Pour l’écriture multidocument, ouvrir dans la même session un second projet de
test enregistré `Dreamsign_MCP_*` (jamais un projet réel) et définir
`DREAMSIGN_REVIT_SECOND_DOCUMENT` avec son titre exact. Le projet actif doit
contenir au moins un mur. `CodeModeCopiesAWallIntoAnotherOpenDocument` copie ce
mur dans le second projet par `--preview`/`--apply`, vérifie que `changes` ne
liste que le second document (`created` ≥ 1) et qu’un plan antérieur devient
`PLAN_STALE`, puis supprime les éléments copiés de la même façon. Avec
`DREAMSIGN_REVIT_OPEN_FILE`, une écriture dans un fichier ouvert par `Open`
doit aussi échouer en `--preview` avec `OPENED_DOCUMENT_CHANGED`.

Vérification manuelle équivalente : remplacer le titre dans
[validation/copy-wall-to-second-document.csx](validation/copy-wall-to-second-document.csx),
lancer `status`, puis `run copy-wall-to-second-document.csx --preview`. Résultat
attendu : `success:true`, `changes_applied:false` et `changes` réduit au second
projet, `active:false`, `created` ≥ 1 ; le projet actif est absent. Lancer
ensuite `--apply PLAN_ID` : `changes_applied:true` et mur visible dans le second
projet ; relancer le même `--apply` doit renvoyer `PLAN_NOT_FOUND`.
Supprimer le mur copié par un script prévisualisé puis appliqué, sans enregistrer.

Ces tests vérifient l’annulation de l’aperçu d’une surface de volume, puis
créent par `--preview`/`--apply` un niveau temporaire et le suppriment de la même
façon. Ils ne sauvegardent pas le modèle et ne créent ni ne ferment d’instance
Revit. Un échec de transport peut laisser un niveau temporaire à vérifier avant
de recommencer.

## Configuration et compatibilité

`--data-dir` ou `DREAMSIGN_MCP_DATA_DIR` choisit le dossier d’état. Le préfixe
des pipes, les identifiants du complément, le code de mise à niveau MSI et le
nom de l’exécutable sont des contrats de compatibilité, pas des noms à renommer.

Pour les captures WPF des tests existants, définir `DREAMSIGN_UI_PREVIEW` ou
`DREAMSIGN_GUARD_PREVIEW` vers un PNG. Ces rendus ne prouvent pas le comportement
sur plusieurs écrans physiques ou avec un lecteur d’écran.
