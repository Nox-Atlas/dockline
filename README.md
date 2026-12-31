# Dockline

Dockline relie un téléphone Android à un PC Windows, en Wi-Fi comme en données mobiles, sans aucun débogage à activer sur le téléphone.

## Ce que fait Dockline

- SMS : lire les conversations, répondre et écrire depuis le PC.
- Notifications du téléphone sur le PC, avec réponse rapide.
- Alerte d'appel, décrocher et raccrocher (la voix reste sur le téléphone), journal et appel depuis le PC.
- Écran du téléphone affiché sur le PC, sans contrôle à distance.
- Presse-papiers : automatique du PC vers le téléphone, en un appui dans l'autre sens.
- Association par QR code, chiffrement de bout en bout.

## Installation

**PC (Windows 10 ou 11) :** lancer `Dockline.exe`. Rien ne s'installe ; les réglages sont dans le dossier `DocklineData` à côté.

**Téléphone (Android 13 ou plus) :** installer l'APK, puis suivre les quatre boutons de l'application. Android bloque d'abord les SMS et les notifications pour une application installée hors store : ouvrir la fiche de l'application, menu en haut à droite, « Autoriser les paramètres restreints ».

**Données mobiles :** déployer [le relais](relay/README.md) sur son compte Cloudflare, saisir son adresse dans Réglages sur le PC, puis rescanner le QR code.

## Compiler

- Android : `cd android && gradle :app:assembleRelease` (signature : `DOCKLINE_KEYSTORE`, `DOCKLINE_KEYSTORE_PASSWORD`).
- Windows : `dotnet publish windows/Dockline.Windows -c Release`.
- Tests : `gradle :core:test`, `dotnet test windows/Dockline.Core.Tests`, `scripts/interop.sh`, `relay/test.mjs`.

## Licence

GPL-3.0. Voir [LICENSE](LICENSE).
