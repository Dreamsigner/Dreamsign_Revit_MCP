# Reprendre le développement

État de référence vérifié le 10 décembre 2026. Cette fiche sert de point d’entrée ;
les sources, Git et les résultats des contrôles priment sur cette photographie.

## Où en est le projet ?

La branche de la version 0.8.0 retire le serveur MCP : Code Mode est la seule
interface. `Dreamsign.Revit.Mcp.exe` fournit `run`, `status`, `api`,
`install-skill`, `configure`, `doctor`, `install`, `uninstall` et `migrate-user` ;
le complément ne connaît plus que `get_active_document` et `run_script`.
Le panneau Revit sélectionne le document et installe le guide de l’assistant.
L’ancien serveur est archivé sous le tag `archive/mcp-server-0.7.0`.

Contrôles de cette branche : tests hors Revit réussis, formatage vérifié et
complément compilé contre Revit 2027. Les tests natifs (`LiveRevitTests`) n’ont
pas été exécutés sur la 0.8.0 et aucun installateur 0.8.0 n’est construit ni publié.

La branche `feature/multi-document` (0.9.0, non publiée) ajoute le Code Mode
multidocument décrit dans [la conception](design/multi-document.md) : phase 1
(lecture) validée dans Revit, phase 2 (écriture dans tous les documents ouverts
de la session, rapport `changes` par document, `PARTIAL_APPLY`) implémentée et
testée hors Revit. La phase 3 (familles et enregistrements) reste à faire.

- La [version stable 0.7.0](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/releases/tag/v0.7.0)
  reste la dernière publiée. Elle contient encore le serveur MCP.
- Le helper `CreateMassSurface` crée une [surface de volume chargeable](DEVELOPMENT.md#créer-une-surface-de-volume-chargeable)
  pendant l’aperçu ou l’application.
- La [procédure d’automatisation interactive](DEVELOPMENT.md#automatiser-une-commande-interactive)
  précise quand un script local peut intervenir et quand demander l’accord de l’utilisateur.

## Décisions à conserver

| Décision | Raison et conséquence |
|---|---|
| Code Mode seul, sans serveur MCP | L’assistant écrit un script ; la ligne de commande et le complément restent les seules surfaces à maintenir |
| Noms historiques conservés | Exécutable, nom de produit, préfixe de pipe, AddInId et UpgradeCode inchangés ; un renommage est une décision séparée |
| Logique en C#, panneau WPF, distribution EXE | Intégration Revit et parcours d’installation cohérents ; les utilisateurs ne compilent pas |
| Ligne de commande séparée du complément | Elle et ses tests fonctionnent sans les DLL Autodesk ; les appels Revit passent par `ExternalEvent` |
| Installation commune, paramètres par utilisateur | Binaires sous Program Files ; cible autorisée et journaux propres à chaque compte |
| Cible explicitement autorisée | Titre et chemin vérifiés ; changer d’onglet n’autorise pas un autre document |
| Préfixe `Dreamsign_MCP_` | Noms des éléments et fichiers de test |
| Licence MIT | Réutilisation avec conservation des mentions ; respecter aussi les licences des dépendances |

Les détails sont dans [l’architecture](../ARCHITECTURE.md),
[l’installation](MACHINE-INSTALLATION.md) et [la sécurité](../SECURITY.md).

## Démarrer une intervention

1. Lire [AGENTS.md](../AGENTS.md), puis cette fiche. Vérifier branche, état Git,
   changements locaux et éventuelles PR avant de créer une branche.
2. Lire seulement le guide du composant concerné dans [l’index](README.md).
   Les commandes de référence sont dans [CONTRIBUTING.md](../CONTRIBUTING.md)
   et [DEVELOPMENT.md](DEVELOPMENT.md) ; le SDK est fixé dans `global.json`.
3. Définir le comportement attendu et son critère de réussite. Conserver les
   changements de formatage séparés des changements fonctionnels.
4. Exécuter les contrôles requis. Un test natif nécessite une autorisation et
   une cible de test dédiée ; ne pas toucher aux modèles utilisateur.
5. Terminer avec le résultat, les contrôles réellement exécutés, leurs limites
   et l’état exact de livraison : local, commit, push, PR, fusion ou release.
   Une fusion ne publie pas automatiquement un installateur.

Les repères propres au poste peuvent être conservés dans `.local/CONTINUER.md`,
ignoré par Git. Son absence sur un autre poste n’empêche pas le développement.
Ne pas publier de chemins personnels, modèles, reçus ou journaux privés.

## Points encore ouverts

- Qualification native de la 0.8.0 et construction de son installateur.
- Test natif de la phase 2 de la 0.9.0 (copie d’un mur entre deux projets de
  test, voir [les tests natifs](DEVELOPMENT.md#tests-natifs)).
- Entrées MCP `dreamsign_revit` écrites par `connect` jusqu’à la 0.7.0 dans les
  configurations de Codex, Claude Desktop ou Cursor : la 0.8.0 ne les retire pas
  et elles échouent au démarrage (`Unknown command: serve`). Les supprimer à la main.
- Signature des binaires : aucun certificat d’éditeur n’est intégré.
- Autres versions Revit et modèles cloud : non validés.
- Accessibilité : essais physiques multi-écrans/DPI et session complète avec
  lecteur d’écran non certifiés.

Ces limites ne forment pas un programme de travaux autorisé. Pour chaque nouvelle
version, appliquer le [guide de publication](RELEASING.md) et requalifier les
binaires après un changement de code.

## Formuler une prochaine demande

```text
Projet : Dreamsign_Revit_MCP
Objectif : comportement à obtenir et problème actuel
Périmètre : composant ou écran concerné
Critère de réussite : exemple concret et résultat attendu
Contraintes : compatibilité, données à préserver, cible de test autorisée
Livraison : modification locale, PR, fusion ou publication
```

Pour un incident, ajouter la version installée, la version Revit, les étapes de
reproduction et le message exact. Retirer secrets et données de modèles des extraits.

## Maintenir cette fiche

Après une fusion, une publication ou une décision qui affecte la reprise, mettre
à jour uniquement les faits concernés et leur date de vérification. Ne pas
ajouter un journal de conversation. Une tâche inachevée doit préciser ce qui
reste à faire et la preuve à obtenir.
