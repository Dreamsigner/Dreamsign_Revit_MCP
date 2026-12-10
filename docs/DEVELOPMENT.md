# Développement

Les commandes de restauration, de tests hors Revit et de formatage sont dans
[CONTRIBUTING.md](../CONTRIBUTING.md). Les responsabilités des projets sont
décrites dans [ARCHITECTURE.md](../ARCHITECTURE.md).

## Compiler le complément

```text
dotnet restore src/Dreamsign.Revit/Dreamsign.Revit.csproj --locked-mode
dotnet build Dreamsign.Revit.MCP.sln -c Release --no-restore
```

Le projet cherche Revit 2027 dans Program Files. Pour un autre emplacement,
ajouter `-p:RevitDirectory=CHEMIN_ABSOLU`. Les DLL Autodesk ne sont pas copiées
dans la distribution. Le serveur et les tests hors Revit restent indépendants
de cette installation.

## Dreamsign Revit Code Mode

Le document actif doit être un fichier Revit existant (`.rvt`, `.rfa`, `.rte`
ou `.rft`). Le panneau Dreamsign MCP autorise le document actif avec **Utiliser
ce document**. La ligne de commande offre la même sélection avec
`configure --document TITRE --path CHEMIN_ABSOLU`. Lorsque Revit crée un document
sans chemin à partir d’un gabarit, enregistrer le document avant de le sélectionner.

Pour travailler sur plusieurs fichiers ouverts dans la même fenêtre, utiliser
**Mode multidocument** dans le panneau. L’autorisation s’applique à la liste
validée pour cette instance de Revit. Fermer le panneau, activer un onglet
autorisé et vérifier la cible avant chaque opération. **Utiliser uniquement ce
document** rétablit le mode à un seul fichier. Un script utilise `Doc` et
`UiDoc` du fichier actif sélectionné pour cette exécution.

Depuis Codex ou PowerShell, lancer `status` pour vérifier la cible.
`run FILE.csx` exécute une lecture. Pour modifier le document, le script ouvre ses
transactions Revit sur `Doc` et les termine avant de rendre la main. Choisir des
API adaptées au document, par exemple `Doc.FamilyManager` dans une famille.

```powershell
Dreamsign.Revit.Mcp.exe run modifier.csx --preview
Dreamsign.Revit.Mcp.exe run modifier.csx --apply PLAN_ID
```

`--preview` annule la transaction de groupe et renvoie `plan_id` ainsi que les
nombres d’éléments créés, modifiés ou supprimés et un échantillon d’identifiants.
Après examen de ce résultat, `--apply` reprend exactement le même script sur le
même document, à la même révision et dans la même vue active. Le plan expire
après cinq minutes et est consommé dès que le script d’application est exécuté.
Le complément compare le nombre de créations et les ensembles d’identifiants
modifiés ou supprimés avant de valider les transactions. Les deux commandes
s’exécutent sans confirmation dans Revit. L’application valide la modification
en mémoire, et l’enregistrement du fichier reste une action séparée.

Utiliser un script déterministe et autonome. Les directives `#load` et `#r`
sont refusées en écriture. Le résumé décrit les éléments concernés.
Pour vérifier des valeurs précises, les faire afficher par le script. Une
annulation de groupe imbriqué rend le suivi des éléments incertain et fait échouer
la simulation ou l’application. Après `TIMEOUT_OUTCOME_UNKNOWN` ou
`ROLLBACK_FAILED`, lire l’état du modèle avant toute nouvelle écriture.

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

Le 9 décembre 2026, un prototype local testé sous Revit 2027.2 a demandé
l’ouverture de **Sous-face du toit** avec `PostCommand` depuis un complément
temporaire. Revit a ouvert l’esquisse environ 51 secondes après l’appel. La
première attente a expiré et le relais a été relancé séparément. Il a détecté
les commandes **Terminer** et **Annuler**, puis tracé et validé le rectangle
sans nouvelle capture. L’API a confirmé une sous-face native de 4 × 3 m, dont
le contour était décalé d’environ 8 mm par rapport à la cible. Le relais était
calibré pour la disposition du ruban et de la fenêtre de cet essai. Le Code Mode
bloque `PostCommand` dans les scripts, et ce prototype reste un essai local.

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

Le complément référence `Dreamsign.Scripting`, seul projet qui dépend de Roslyn
(`Microsoft.CodeAnalysis.CSharp.Scripting`). Server et Contracts n’en dépendent pas ;
`ArchitectureTests` le vérifie. La compilation du complément copie
`Dreamsign.Scripting.dll` et les quatre `Microsoft.CodeAnalysis*.dll` dans
`src/Dreamsign.Revit/bin/Release/net10.0-windows`. Pour préparer la distribution
avec le complément :

```text
dotnet build src/Dreamsign.Revit -c Release --no-restore
dotnet publish src/Dreamsign.Server -c Release --no-restore -p:IncludeRevitAddin=true -o DOSSIER
```

Le dossier `addin` produit contient ces DLL ; `install` refuse un dossier qui ne les
contient pas. Les tests hors Revit couvrent la compilation, le plafond de sortie et
la ligne de commande (`ScriptingTests`, `CodeModeCommandTests`). L’exécution dans
Revit (groupe annulé, chargement de Roslyn par Revit 2027) exige une vérification
native autorisée sur un modèle `Dreamsign_MCP_`.

Le guide de l’assistant, `skills/dreamsign-revit-code-mode/SKILL.md`, est la seule
source : `Dreamsign.Server` l’intègre comme ressource et `install-skill` l’écrit
dans le dossier de compétences de Claude Code ou de Codex en remplaçant
`Dreamsign.Revit.Mcp.exe` par le chemin absolu de l’exécutable
(`SkillInstallationTests`). Pour essayer la commande sans toucher aux dossiers
personnels, passer `--client Claude --skills-dir DOSSIER_ABSOLU_TEMPORAIRE`.

## Tests natifs

Utiliser exclusivement un projet enregistré préfixé `Dreamsign_MCP_`, avec le
complément 0.6 chargé. Configurer une cible et un dossier d’état réservés au test :

```text
Dreamsign.Revit.Mcp.exe configure --document TITRE --path CHEMIN_ABSOLU_RVT --pid PID --data-dir DOSSIER_TEST
```

Dans le terminal de test, définir `DREAMSIGN_RUN_REVIT_TESTS=1`,
`DREAMSIGN_REVIT_TEST_DATA_DIR` vers ce dossier et `DREAMSIGN_TEST_SERVER_EXE`
vers le serveur publié. Définir aussi `DREAMSIGN_REVIT_MASS_TEMPLATE` avec le
chemin absolu d’un gabarit de volume conceptuel pour l’aperçu de la surface,
puis exécuter :

```text
dotnet test tests/Dreamsign.Tests/Dreamsign.Tests.csproj -c Release --filter FullyQualifiedName~LiveRevitTests
```

Ces tests lisent le document, vérifient l’annulation de l’aperçu d’une famille de
volume, créent des niveaux temporaires pour vérifier les plans et captures,
puis retirent ces niveaux. Ils ne sauvegardent pas le modèle.
Un échec de transport peut laisser un élément temporaire à vérifier avant de
recommencer. Ils ne créent ni ne ferment d’instance Revit.

## Configuration et compatibilité

`--data-dir` ou `DREAMSIGN_MCP_DATA_DIR` choisit le dossier d’état. Le profil peut
être fixé par `--profile` ou `ASTRA_MCP_PROFILE`. Les variables du complément
`ASTRA_REVIT_FAMILY_ROOT` et `ASTRA_REVIT_TEST_TEMPLATE` sont conservées.

`create_test_project` exige une instance à l’accueil et un PID explicite ;
`ASTRA_REVIT_TEST_TEMPLATE` doit désigner un gabarit RTE existant avant son démarrage.
Un fichier existant n’est jamais écrasé. Le préfixe des pipes et les identifiants
historiques du complément sont des contrats de compatibilité, pas des noms à renommer.

Pour les captures WPF des tests existants, définir `DREAMSIGN_UI_PREVIEW` ou
`DREAMSIGN_GUARD_PREVIEW` vers un PNG. Ces rendus ne prouvent pas le comportement
sur plusieurs écrans physiques ou avec un lecteur d’écran.
