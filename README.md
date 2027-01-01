# Dockline

Dockline relie un téléphone Android à un PC Windows, en Wi-Fi comme en données mobiles, sans aucun débogage à activer sur le téléphone.

## Ce que fait Dockline

- SMS : lire les conversations, répondre et écrire depuis le PC.
- Notifications du téléphone sur le PC, avec réponse rapide.
- Alerte d'appel, décrocher et raccrocher (la voix reste sur le téléphone), journal et appel depuis le PC.
- Écran du téléphone affiché sur le PC.
- Fichiers dans les deux sens, et notifications effaçables depuis le PC.

## Deux applications Android

- **Dockline** : sans service d'accessibilité ni accès aux réglages système. Pas de contrôle depuis le PC.
- **Dockline Complète** : ajoute la souris et le clavier du PC sur le téléphone et la baisse de luminosité pendant le partage. **Certaines applications bancaires peuvent la signaler ou refuser de fonctionner tant qu'elle est installée.**

La même application PC sert aux deux. N'installer qu'une des deux sur le téléphone. Aucune n'est garantie d'être acceptée par une application bancaire.
- Presse-papiers : automatique du PC vers le téléphone, en un appui dans l'autre sens.
- Association par QR code, chiffrement de bout en bout.

## Installation

**PC (Windows 10 ou 11) :** lancer `Dockline.exe`. Rien ne s'installe ; les réglages sont dans le dossier `DocklineData` à côté.

**Téléphone (Android 13 ou plus) :** installer l'APK, puis suivre les quatre boutons de l'application. Android bloque d'abord les SMS et les notifications pour une application installée hors store : ouvrir la fiche de l'application, menu en haut à droite, « Autoriser les paramètres restreints ».

**Données mobiles :** déployer [le relais](relay/README.md) sur son compte Cloudflare, saisir son adresse dans Réglages sur le PC, puis rescanner le QR code.

## Compiler

- Android : `cd android && gradle :app:assembleRelease` (les deux applications ; `assembleLiteRelease` ou `assembleFullRelease` pour une seule ; signature : `DOCKLINE_KEYSTORE`, `DOCKLINE_KEYSTORE_PASSWORD`).
- Windows : `dotnet publish windows/Dockline.Windows -c Release`.
- Tests : `gradle :core:test`, `dotnet test windows/Dockline.Core.Tests`, `scripts/interop.sh`, `relay/test.mjs`.

## Licence

GPL-3.0. Voir [LICENSE](LICENSE).
