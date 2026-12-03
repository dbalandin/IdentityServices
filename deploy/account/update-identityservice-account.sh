#!/usr/bin/env bash
##########################################################
# Update and restart identityservice-idm (portal)
# Author: oblakotech
# Contact: developers@rulink.io
# Last edit: 2026120301
##########################################################

set -e

CONTAINERNAME="identityservice-account"
# 1654 — пользователь app (APP_UID) образа .NET, от него работает контейнер (как у остальных .NET-сервисов стенда)
CONTAINERUSER="1654"
ROOT_DIR="/opt/services"
SCRIPT_DIR="${ROOT_DIR}/z-config"
CONFIG_DIR="${SCRIPT_DIR}/${CONTAINERNAME}"
SERVICE_DIR="${ROOT_DIR}/${CONTAINERNAME}"
COMPOSE_DIR="rulink-compose"

echo "Update and restart ${CONTAINERNAME}"
echo "Make services resources"
sudo mkdir -p "${ROOT_DIR}"
sudo mkdir -p "${SERVICE_DIR}"

echo "Copy settings to resources folder"
sudo cp -r "${CONFIG_DIR}/." "${SERVICE_DIR}/"
echo "-------------------------------"

echo "Set owner to ${SERVICE_DIR} at end"
sudo chown -R "${CONTAINERUSER}":"${CONTAINERUSER}" "${SERVICE_DIR}"
# аудит безопасности 01.12.2026 (L5): ключи DataProtection — 700 (только uid контейнера), рабочая папка — 750
# (было chmod -R 755 → ключи читались всеми пользователями хоста)
sudo chmod 750 "${SERVICE_DIR}"
sudo chmod -R u+rwX,go-rwx "${SERVICE_DIR}/data-protection-keys"
sudo chmod -R u+rwX,g+rX "${SERVICE_DIR}/logs" "${SERVICE_DIR}/resources" 2>/dev/null || true
echo "-------------------------------"

cd "${ROOT_DIR}/${COMPOSE_DIR}"
CONTAINERID=$(docker ps -aqf "name=${CONTAINERNAME}")
echo "ContainerID: ${CONTAINERID}"
echo "------------------------------"

echo "Restart service ${CONTAINERNAME}. Wait 6 sec"
sudo docker restart "${CONTAINERID}"
CONTAINERID=$(docker ps -aqf "name=${CONTAINERNAME}")
echo "ContainerID: ${CONTAINERID}"
echo "------------------------------"

sleep 6
echo "Service restarted"
sudo docker compose ps
sudo docker compose logs ${CONTAINERNAME} --tail=30
echo "------------------------------"

echo "Script completed"
echo "-------------------------------"
echo ""
