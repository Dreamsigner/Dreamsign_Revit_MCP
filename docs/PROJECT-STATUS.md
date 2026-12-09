# Reprendre le développement

État de référence vérifié le 9 décembre 2026. Cette fiche sert de point d’entrée ;
les sources, Git et les résultats des contrôles priment sur cette photographie.

## Où en est le projet ?

La version 0.7.0 comprend Code Mode pour les documents Revit enregistrés
(`.rvt`, `.rfa`, `.rte`, `.rft`). La commande `run` reste en lecture seule
par défaut. Le parcours `--preview` puis `--apply` permet de modifier le
document autorisé. Le complément Revit 2027 compile et 149 tests hors Revit
passent pour cette version. La sélection et l’exécution des nouveaux formats
dans Revit restent à valider. Voir le [guide Code Mode](DEVELOPMENT.md#dreamsign-revit-code-mode).

Le helper `CreateMassSurface` crée une [surface de volume chargeable](DEVELOPMENT.md#créer-une-surface-de-volume-chargeable)
dans l’aperçu ou l’application de Code Mode. Un essai natif opt-in sur un projet dédié vérifie
la création d’une face verticale et l’annulation de l’aperçu.

L’essai du 9 décembre 2026 a confirmé l’ouverture de **Sous-face du toit** via
`PostCommand` depuis un complément temporaire et la création d’une sous-face
native par un script local. Le relais a été relancé après l’expiration de la
première attente. La [procédure d’automatisation interactive](DEVELOPMENT.md#automatiser-une-commande-interactive)
précise quand le script peut intervenir et quand demander l’accord de l’utilisateur.

- La [version 0.6.0](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/releases/tag/v0.6.0)
  est publiée en version stable depuis le 18 octobre 2026. L’EXE, sa provenance et
  son SHA-256 sont disponibles ; un téléchargement public complet a été vérifié.
- La [version stable 0.7.0](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/releases/tag/v0.7.0)
  fournit le même installateur Windows x64 que la préversion, sa somme SHA-256
  et sa provenance de compilation. La qualification complète de cet installateur
  et les essais natifs des nouveaux formats restent à réaliser.
- La [PR #4](https://github.com/Dreamsigner/Dreamsign_Revit_MCP/pull/4) est fusionnée
  dans `main` au commit `5af1e59`. Elle apporte formatage C#, documentation et
  contrôles automatiques ; les fichiers C# existants ont conservé les mêmes
  jetons syntaxiques. Elle n’a pas reconstruit ni remplacé l’installateur publié.
- Dernière validation de cette branche de qualité : 68 tests hors Revit et
  2 tests natifs réussis, compilation de la solution et de l’action MSI sans
  avertissement. Les tests natifs utilisaient le complément installé 0.6 et le
  serveur publié de la branche, sur un modèle de test dédié ; leur niveau
  temporaire a été supprimé sans enregistrer le modèle.
- Le rapport [de qualification 0.6](VALIDATION-0.6.md) conserve les 63 tests hors
  Revit du paquet qualifié. Les 5 tests supplémentaires de la PR contrôlent les
  frontières entre projets et les liens documentaires. Ne pas confondre ces bilans.

## Décisions à conserver

| Décision | Raison et conséquence |
|---|---|
| Logique en C#, panneau WPF, distribution EXE | Intégration Revit et parcours d’installation cohérents ; les utilisateurs ne compilent pas |
| Serveur séparé du complément | Le serveur et ses tests fonctionnent sans les DLL Autodesk ; les appels Revit passent par `ExternalEvent` |
| Installation commune, paramètres par utilisateur | Binaires sous Program Files ; autorisations de modèles et configuration propres à chaque compte |
| Cible explicitement autorisée | Vérifier titre, chemin et identité du document ; changer d’onglet n’autorise pas un autre modèle |
| Préfixe `Dreamsign_MCP_` | Noms des nouveaux éléments et fichiers de test ; conserver les identifiants historiques nécessaires à la compatibilité |
| Interface rouge, noire et blanche | Présentation sobre, hiérarchie lisible et états accessibles ; vérifier visuellement toute modification |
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

- Signature des binaires : aucun certificat d’éditeur n’est intégré.
- Autres versions Revit et modèles cloud : non validés.
- Accessibilité : essais physiques multi-écrans/DPI et session complète avec
  lecteur d’écran non certifiés ; les rendus et contrôles automatisés ne les remplacent pas.
- Erreur 2203 du parcours automatisé 0.5 : historique non résolu par la seule
  réussite des cycles 0.6.
- Charte graphique : son évolution a été envisagée, sans nouveau périmètre
  d’implémentation approuvé. Ne pas lancer une refonte sur ce seul constat.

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
à jour uniquement les faits concernés et leur date de vérification. Conserver les
résultats historiques dans leur rapport ; ne pas ajouter un journal de conversation.
Une tâche inachevée doit préciser ce qui reste à faire et la preuve à obtenir.
