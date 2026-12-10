# Dreamsign Revit MCP

[![Tests](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/actions/workflows/test.yml/badge.svg)](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/actions/workflows/test.yml)
[![Licence MIT](https://img.shields.io/badge/Licence-MIT-black.svg)](LICENSE)

Dreamsign Revit Code Mode permet à un assistant (Claude Code, Codex) de lire et
de modifier un document **Revit 2027 sur Windows** en écrivant un court script C#.
L’exécutable `Dreamsign.Revit.Mcp.exe` envoie le script au complément Revit, qui
l’exécute sur le document autorisé et renvoie sa sortie sur une ligne JSON.
Tout reste local à la session Windows.

Depuis la version 0.8.0, le serveur MCP et ses outils ont été retirés : Code Mode
est la seule interface. Le nom du produit, de l’exécutable et du panneau est
conservé pour la compatibilité.

## Installation

Les installateurs sont publiés dans les **[Releases](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/releases)**.
Consulter les notes de la version téléchargée pour son périmètre et son empreinte
SHA-256. Aucune compilation n’est demandée aux utilisateurs.

1. Lancer `Dreamsign_MCP_Setup_0.8.0.exe` avec l’autorisation administrateur.
2. Ouvrir Revit 2027 dans la session habituelle, sans droits administrateur.
3. Ouvrir un document enregistré, puis **Compléments → Dreamsign MCP**.
4. Cliquer sur **Utiliser ce document**, puis sur **Installer le guide de l’assistant**.
5. Fermer le panneau avec **Terminer** et ouvrir une nouvelle session de l’assistant.

Le complément est chargé au lancement de Revit. Les binaires ne sont pas signés :
une confirmation Windows ou Revit peut être nécessaire. Chaque utilisateur
conserve ses propres paramètres. Pour migrer depuis 0.5 ou désinstaller,
voir le [guide d’installation](docs/MACHINE-INSTALLATION.md).

![Panneau Dreamsign MCP](docs/images/control-panel.png)

## Utilisation

Poser la question dans l’assistant, par exemple « Combien de murs par niveau ? ».
L’assistant écrit un script et lance l’une des commandes suivantes :

| Commande | Rôle |
|---|---|
| `status` | Document cible, révision et jeton du document |
| `run FICHIER.csx` | Exécute le script en lecture seule |
| `run FICHIER.csx --preview` | Simule une écriture, l’annule et renvoie un `plan_id` |
| `run FICHIER.csx --apply PLAN_ID` | Applique exactement le script prévisualisé |
| `api [MOT]` | Signatures des aides disponibles dans les scripts |
| `install-skill` | Installe ou met à jour le guide de l’assistant |
| `configure`, `doctor`, `install`, `uninstall`, `migrate-user` | Ciblage, diagnostic et installation ; voir `help` |

Code Mode accepte les projets (`.rvt`), les familles (`.rfa`), les gabarits de
projet (`.rte`) et de famille (`.rft`) enregistrés. Un document créé à partir
d’un gabarit doit d’abord être enregistré. La procédure d’écriture est décrite
dans le [guide de développement](docs/DEVELOPMENT.md#dreamsign-revit-code-mode).

Le guide de l’assistant peut aussi être installé en ligne de commande :

```powershell
& "C:\Program Files\DreamsignRevitMCP\0.8.0\Dreamsign.Revit.Mcp.exe" install-skill
```

La commande écrit `dreamsign-revit-code-mode\SKILL.md` dans `%USERPROFILE%\.claude\skills`
(ou `%CLAUDE_CONFIG_DIR%\skills`) et dans `%USERPROFILE%\.codex\skills`
(ou `%CODEX_HOME%\skills`). `--client Claude` ou `--client Codex` limite
l’installation à un assistant ; `--skills-dir DOSSIER_ABSOLU` choisit un autre
dossier pour cet assistant. Les exemples du guide utilisent le chemin complet de
l’exécutable. Un guide différent déjà présent est sauvegardé en `SKILL.md.bak`.
Relancer la commande après chaque mise à jour.

## Limites

- La cible est vérifiée par titre et chemin complet ; changer d’onglet ne change
  pas son autorisation.
- Après `TIMEOUT_OUTCOME_UNKNOWN` ou `ROLLBACK_FAILED`, relire l’état du modèle
  avant toute nouvelle écriture : rien n’est relancé automatiquement.
- Le panneau est modal : le fermer avant de lancer une commande.
- Une seule opération à la fois par dossier d’état ; une seconde attend
  quelques secondes puis échoue avec un message explicite.
- Le refus de certaines API (dialogues, enregistrement, `Process`, `Thread.Sleep`…)
  évite des erreurs, mais ne constitue pas une sandbox : voir [SECURITY.md](SECURITY.md).
- Les autres versions de Revit et les modèles cloud ne sont pas validés.

## Développement

Pour reprendre le projet, commencer par la [fiche de reprise](docs/PROJECT-STATUS.md).
C#/.NET 10, WPF et installateur WiX/Burn. Lire [CONTRIBUTING.md](CONTRIBUTING.md)
pour les commandes, [ARCHITECTURE.md](ARCHITECTURE.md) pour les composants et
l’[index documentaire](docs/README.md) pour les guides spécialisés.

Code sous [licence MIT](LICENSE) ; [notices des dépendances](THIRD-PARTY-NOTICES.md).
Projet indépendant, sans affiliation à Autodesk.
