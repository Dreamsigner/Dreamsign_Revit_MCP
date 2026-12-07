# Dreamsign Revit MCP

[![Tests](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/actions/workflows/test.yml/badge.svg)](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/actions/workflows/test.yml)
[![Licence MIT](https://img.shields.io/badge/Licence-MIT-black.svg)](LICENSE)

Serveur MCP local pour explorer et modifier un projet **Revit 2027 sur Windows**
avec Codex, Claude Desktop, Cursor ou un autre assistant compatible MCP.

Le complément Revit permet de choisir explicitement le projet autorisé et de
configurer l’assistant. Le serveur fournit les outils ; l’assistant interprète
les demandes. La connexion reste locale.

## Installation

Les installateurs publiés sont disponibles dans les **[Releases](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/releases)**.
La documentation de cette branche décrit la version **0.6** ; consulter les notes
de la release téléchargée pour connaître son périmètre et son empreinte SHA-256.
Aucune compilation n’est demandée aux utilisateurs.

Pour 0.6 :

1. Lancer `Dreamsign_MCP_Setup_0.6.0.exe` avec l’autorisation administrateur.
2. Ouvrir Revit 2027 dans la session habituelle, sans droits administrateur.
3. Ouvrir un projet enregistré, puis **Compléments → Dreamsign MCP**.
4. Cliquer sur **Utiliser ce projet**, choisir l’assistant et configurer la connexion.
5. Fermer le panneau avec **Terminer**, puis recharger la connexion MCP dans l’assistant.

Le complément est chargé au lancement de Revit. Les binaires ne sont pas signés :
une confirmation Windows ou Revit peut être nécessaire. Chaque utilisateur
conserve ses propres paramètres. Pour migrer depuis 0.5 ou désinstaller,
voir le [guide d’installation](docs/MACHINE-INSTALLATION.md).

![Panneau Dreamsign MCP](docs/images/control-panel-0.6.png)

## Fonctions

| Usage | Outils |
|---|---|
| Inspection | Niveaux, recherche d’éléments, familles, types et propriétés |
| Modélisation | Murs, portes, fenêtres, pièces, étiquettes, quadrillages et composants |
| Automatisation | Allèges, repères, étiquetage et lots préparés |
| Vérification | Prévisualisation, plans à usage unique et comparaison de captures |

Exemples : « Liste les niveaux sans modifier le modèle » ou « Prépare le passage
des allèges de ces fenêtres à 0,80 m ». Commencer par le mode **Lecture seule**.
Les dimensions sont en mètres et les surfaces en m².

## Dreamsign Revit Code Mode

Dreamsign Revit Code Mode est une autre façon de travailler, en cours de
développement (non publiée en 0.6.0) : au lieu d’appeler des outils MCP,
l’assistant écrit un court script C#, le complément l’exécute dans Revit contre
le document autorisé et renvoie la sortie du script. La commande `run` sans
option fonctionne en **lecture seule**. Pour préparer et appliquer une écriture,
voir le [guide de développement](docs/DEVELOPMENT.md#dreamsign-revit-code-mode).

La version de développement accepte les projets (`.rvt`), les familles (`.rfa`),
les gabarits de projet (`.rte`) et les gabarits de famille (`.rft`) ouverts
directement dans Revit avec leur chemin de fichier. Dans le panneau Dreamsign MCP,
cliquer sur **Utiliser ce document** pour autoriser le document actif. Si Revit crée
un nouveau document à partir d’un gabarit, enregistrer d’abord ce document.

Avec **Claude Code** ou **Codex**, installer le guide de l’assistant :

```powershell
& "C:\Program Files\DreamsignRevitMCP\0.6.0\Dreamsign.Revit.Mcp.exe" install-skill
```

La commande écrit `dreamsign-revit-code-mode\SKILL.md` dans `%USERPROFILE%\.claude\skills`
(ou `%CLAUDE_CONFIG_DIR%\skills`) et dans `%USERPROFILE%\.codex\skills`
(ou `%CODEX_HOME%\skills`). `--client Claude` ou `--client Codex` limite
l’installation à un assistant ; `--skills-dir DOSSIER_ABSOLU` choisit un autre
dossier pour cet assistant. Les exemples du guide utilisent le chemin complet de
l’exécutable, sans modifier le `PATH`. Un guide différent déjà présent est
sauvegardé en `SKILL.md.bak`. Relancer la commande après une mise à jour.

Ensuite, poser simplement la question dans l’assistant, par exemple « Combien de
murs par niveau ? ». L’assistant utilise `status`, `run FICHIER.csx` et
`api [MOT]` ; chaque commande renvoie une ligne JSON.

## Limites

La cible est vérifiée par titre et chemin complet ; changer d’onglet ne change
pas son autorisation. Après un délai dépassé, relire l’état du modèle avant toute
nouvelle écriture : les opérations ne sont pas relancées automatiquement.
Le panneau modal doit être fermé avant les appels MCP.

Les autres versions de Revit et les modèles cloud ne sont pas validés.
Le [rapport 0.6](docs/VALIDATION-0.6.md) distingue tests automatisés, essais réels
et limites connues. Une reconstruction depuis une image nécessite une analyse
préalable des dimensions, types et hôtes.

## Développement

Pour reprendre le projet, commencer par la [fiche de reprise](docs/PROJECT-STATUS.md).

C#/.NET 10, WPF et installateur WiX/Burn. Lire [CONTRIBUTING.md](CONTRIBUTING.md)
pour les commandes, [ARCHITECTURE.md](ARCHITECTURE.md) pour les composants et
l’[index documentaire](docs/README.md) pour les guides spécialisés.
Voir [SECURITY.md](SECURITY.md) pour le modèle de sécurité et les signalements.

Code sous [licence MIT](LICENSE) ; [notices des dépendances](THIRD-PARTY-NOTICES.md).
Projet indépendant, sans affiliation à Autodesk.
