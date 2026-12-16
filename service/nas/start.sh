#!/bin/sh
# Einfacher Start ohne systemd (z. B. per Aufgabenplaner "Beim Systemstart"):  sh start.sh
cd "$(dirname "$0")" || exit 1
mkdir -p data
nohup ./fritznetmonitor-service --config ./config.json >> data/console.log 2>&1 &
echo "FritzNetMonitor-Dienst gestartet (PID $!). Statusseite: http://<Adresse-des-NAS>:8484/"
