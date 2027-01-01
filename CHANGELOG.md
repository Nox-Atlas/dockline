# Changelog

## 0.6.0

- Fichiers entre PC et téléphone : bouton ou glisser-déposer sur le PC (reçus dans Téléchargements/Dockline), « Envoyer au PC » dans le partage Android ou dans l'application (reçus dans Téléchargements\\Dockline). Aucune permission ajoutée.
- Notifications : effacer une par une ou « Tout effacer » depuis le PC, ce qui les efface aussi sur le téléphone.
- Les deux applications Android et l'application PC doivent être mises à jour.

## 0.5.2

- PC seulement : le journal note le nombre de conversations reçues, et l'appli signale quand le téléphone n'en envoie aucune.

## 0.5.1

- Deux applications Android : « Dockline » (allégée, identifiant inchangé) et « Dockline Complète » (contrôle souris et clavier, baisse de luminosité).
- PC : les boutons de contrôle n'apparaissent qu'avec Dockline Complète.

## 0.5.0

- Version allégée : plus de service d'accessibilité (ni souris ni clavier du PC sur le téléphone), plus de baisse de luminosité, ouverture d'une appli confirmée par un toucher sur le téléphone.
- Permissions retirées : réception des SMS, réglages système, demande d'exemption de batterie (à régler à la main).

## 0.4.2

- Appel lancé depuis le PC : haut-parleur activé si aucun écouteur ni casque n'est connecté au téléphone. Appel décroché depuis le PC : inchangé. L'application Windows reste en 0.4.1.

## 0.4.1 (2026-12-31)

- PC : bouton « Appeler via Mobile connecté » dans l'onglet Appels, pour parler depuis le PC. L'application Android reste en 0.4.0.

## 0.4.0 (2026-12-31)

- SMS envoyés du PC : affichés aussitôt avec leur état (envoi, envoyé, non envoyé) ; envoi possible avec deux SIM réglées sur « toujours demander ».
- Les messages écrits ou reçus sur le téléphone rafraîchissent le PC.
- Onglet Appels : journal et appel lancé depuis le PC (le son reste sur le téléphone).
- Onglet Applis : ouvrir une appli du téléphone et la voir dans Écran.
- Dates d'une autre année affichées avec l'année.

## 0.3.1 (2026-12-31)

- Connexion : réseau local et relais essayés en même temps, reprise rapide après une coupure ou une veille.
- Le téléphone renouvelle sa liaison avec le relais au réveil.
- Saisie inactive tant qu'aucun destinataire n'est choisi ; les échecs de connexion sont écrits dans le journal.

## 0.3.0 (2026-12-31)

- Nouvelle interface sur PC (WPF) et sur téléphone (Jetpack Compose), en clair et en sombre selon le système.
- Recherche dans les conversations, pastilles des messages non lus, écran du téléphone intégré à la fenêtre.
- Association et réglages conservés.

## 0.2.1 (2026-12-31)

- La luminosité du téléphone descend au minimum pendant le partage d'écran (autorisation à donner dans l'appli) et revient à la fin.

## 0.2.0 (2026-12-31)

- Écran du téléphone sur le PC (H.264), par le réseau local ou le relais.
- Contrôle à la souris et au clavier, par un service d'accessibilité désactivé par défaut.

## 0.1.3 (2026-12-31)

- Un SMS envoyé depuis le PC apparaît dans la conversation.
- Les notifications déjà affichées sur le téléphone sont reprises à la connexion.
- Le PC signale quand l'accès aux notifications n'est pas accordé.

## 0.1.2 (2026-12-31), PC seulement

- Le PC trouve le téléphone seul sur le réseau local.

## 0.1.1 (2026-12-31)

- Corrige le plantage au scan du QR code.
- Bouton pour copier le rapport du dernier plantage.

## 0.1.0 (2026-12-31)

- Première version : SMS, notifications avec réponse, alertes d'appel, presse-papiers, association par QR code.
