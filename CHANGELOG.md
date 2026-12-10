# Historique des changements

## 0.9.0 — non publiée

### Ajouts
- Lecture multidocument : `Docs` (documents ouverts de la session Revit, sans les liens), `DocByTitle(titre)` (erreur explicite si le titre est absent ou ambigu) et `Open(chemin)`, qui renvoie le document ouvert correspondant ou ouvre en arrière-plan un `.rvt`/`.rfa` existant, puis le ferme sans enregistrer en fin de script, y compris après une erreur ou un dépassement de délai. Un fichier partagé est détaché du central. `Doc` reste le document actif.
- `status` liste jusqu’à 50 documents ouverts (titre, chemin, actif, famille).
- Écriture multidocument : `--preview` et `--apply` peuvent modifier tous les documents ouverts dans l’interface Revit, par exemple pour copier des éléments d’un projet à l’autre avec `ElementTransformUtils.CopyElements`. Chaque document est encadré par un groupe de transactions ; l’application compare les effets document par document et ne valide rien en cas d’écart.
- Nouveau code `PARTIAL_APPLY` si Revit valide certains documents seulement (statut de chaque document dans `documents`), et `OPENED_DOCUMENT_CHANGED` pour une écriture dans un document ouvert par `Open`, qui reste en lecture seule.

### Changements
- Le mode lecture annule et refuse (`WRITE_IN_READ_MODE`) toute modification d’un document de la session ou ouvert par le script, et plus seulement du document actif.
- `changes` devient une liste : un objet par document modifié (`document`, `path`, `active`, compteurs et identifiants). Les documents sans changement n’y figurent pas.
- Le plan d’application est aussi lié à l’ensemble des documents ouverts de la session et à leurs révisions : un document modifié, fermé ou ouvert entre l’aperçu et l’application donne `PLAN_STALE`.
- `FOREIGN_DOCUMENT_CHANGED` ne concerne plus qu’un document que le complément n’a pas pu encadrer, par exemple créé pendant le script ; ses modifications ne sont pas annulées.
- Nouveau code `DOCUMENT_NOT_CLOSED` si un document ouvert par `Open` ne peut pas être refermé.
- La ligne de commande exige un complément 0.9.0 ou plus récent (`UPGRADE_REQUIRED` sinon).

## 0.8.0 — 10 décembre 2026

### Retraits
- Serveur MCP supprimé : commande `serve`, profils d’outils (`ASTRA_MCP_PROFILE`), commandes `catalog` et `connect`, commandes internes `setup-*` de l’ancien installateur par utilisateur, et dépendances ModelContextProtocol, Microsoft.Extensions.Hosting et Tomlyn. L’ancien code est archivé sous le tag `archive/mcp-server-0.7.0`.
- Le complément ne garde que les opérations `get_active_document` et `run_script` ; les 23 autres outils (requêtes, lots, captures, flux, création de projet de test) sont retirés.
- Le panneau Revit ne configure plus de client MCP. Les entrées `dreamsign_revit` écrites par les versions précédentes dans Codex, Claude Desktop ou Cursor ne sont pas retirées et doivent être supprimées à la main.

### Changements
- Sans argument, l’exécutable affiche l’aide.
- Le panneau Revit installe le guide de l’assistant pour Claude Code et Codex.

### Corrections
- Le contrôle de version du complément compare à une version minimale (0.7.0) au lieu d’une liste figée ; le message `UPGRADE_REQUIRED` indique les versions requise et détectée.
- Après l’analyse de la ligne de commande, tout échec, y compris inattendu, produit l’erreur JSON sur une ligne (`INVALID_ARGUMENTS`, `STATE_ERROR` ou `INTERNAL_ERROR`) au lieu d’une trace. Un dépassement de délai d’expression régulière lors de la validation devient une erreur d’argument.
- Une commande lancée pendant une autre opération sur le même dossier d’état attend jusqu’à cinq secondes, puis échoue avec un message explicite.
- `Thread.Sleep`, les boîtes de message WPF, Windows Forms et Visual Basic sont refusés à la compilation des scripts (`DS0001`).
- Une tâche mise en file dans le complément expire au terme de l’attente de l’opération (110 s pour un script) au lieu de 25 s.

## 0.7.0 — 9 décembre 2026

### Ajouts
- Dreamsign Revit Code Mode, mode lecture : `run FICHIER.csx` exécute un script C# dans Revit contre le projet autorisé et renvoie une sortie JSON compacte sur une ligne, plafonnée à 8 000 caractères (`--max-output` de 256 à 100 000). Compilation Roslyn hors du thread Revit ; exécution dans un groupe de transactions toujours annulé ; toute modification du modèle échoue (`WRITE_IN_READ_MODE`) et est annulée ; avertissements Revit renvoyés dans la sortie, jamais affichés.
- Écriture préparée par `--preview`, puis application du même script avec `--apply` et un plan à usage unique, sous contrôle de l’identité et de la révision du document.
- Prise en charge des documents enregistrés `.rvt`, `.rfa`, `.rte` et `.rft`, et helper `CreateMassSurface` pour créer une surface de volume chargeable depuis un contour plan.
- Commandes `status` (cible, révision, jeton) et `api [MOT]` (signatures des aides de script).
- Guide pour l’assistant : `skills/dreamsign-revit-code-mode/SKILL.md`, intégré au serveur.
- Commande `install-skill [--client Claude|Codex|All] [--skills-dir DOSSIER]` : installe le guide pour Claude Code et Codex, avec le chemin absolu de l’exécutable dans les exemples de commandes ; sauvegarde `SKILL.md.bak` d’un guide différent, aucune écriture si le contenu est identique.
- L’opération `run_script` n’est publiée dans aucun profil MCP.
- Le guide précise le recours aux scripts locaux et aux captures ciblées lors des commandes interactives de Revit.

### Qualification
- La 0.7.0 a d’abord été publiée en préversion puis promue en stable avec le même installateur. La qualification complète du cycle d’installation et les essais natifs des nouveaux formats restent à réaliser pour ce paquet. Le prototype local de commande interactive par `PostCommand` reste expérimental.

## 0.6.0 — 18 octobre 2026

### Ajouts
- Interface WPF rouge, noire et blanche, contrôles cohérents, footer visible et mise en page adaptable.
- Installation commune à l’ordinateur, avec serveur détecté automatiquement pour chaque utilisateur.
- Migration explicite d’un ancien manifeste utilisateur, sauvegardé avant retrait.
- Désinstallation bloquée tant que Revit est ouvert : liste des sessions actualisée chaque seconde, rappel d’enregistrer les projets et poursuite explicite après fermeture. Aucune fermeture forcée ; refus immédiat en mode silencieux.

### Changements
- Manifeste commun installé sous Program Files, emplacement exigé par Revit 2027 ; migration et détection de conflits utilisent le même chemin.
- Construction de l’installateur refusée si la version du serveur ou d’une DLL Dreamsign ne correspond pas à celle du paquet, afin d’éviter d’embarquer des sorties de compilation anciennes.
- Connexion de l’assistant disponible après sélection du projet et détection du serveur.
- Distinction de l’instance ciblée dans le panneau ; un même fichier dans une autre instance ne devient pas implicitement autorisé.
- Journaux personnels du bridge, séparés par processus, hors du répertoire des binaires.

### Migration
La portée de l’installation passe d’un utilisateur à l’ordinateur. Une
autorisation administrateur est nécessaire pour installer ; voir le
[guide de migration](docs/MACHINE-INSTALLATION.md). Ce paquet ne remplace pas
automatiquement les installations 0.5 des autres comptes.
