#!/usr/bin/env bash
##########################################################
# Set up identityservice-idm (portal) service
# Author: oblakotech
# Contact: developers@rulink.io
# Last edit: 20261203101
##########################################################

set -e

CONTAINERNAME="identityservice-account"
# 1654 — пользователь app (APP_UID) в образах mcr.microsoft.com/dotnet: от него работает контейнер
# (USER $APP_UID в Dockerfile), поэтому рабочая папка сервиса и каталоги volume должны принадлежать
# ему — та же конвенция, что у остальных .NET-сервисов стенда (update-cadastralservice.sh и др.)
CONTAINERUSER="1654"
ROOT_DIR="/opt/services"
SCRIPT_DIR="${ROOT_DIR}/z-config"
CONFIG_DIR="${SCRIPT_DIR}/${CONTAINERNAME}"
SERVICE_DIR="${ROOT_DIR}/${CONTAINERNAME}"
RULINK_COMPOSE="${SCRIPT_DIR}/rulink-compose/compose.yaml"
RULINK_ENV="${SCRIPT_DIR}/rulink-compose/.env"
SITE_DIR="${SCRIPT_DIR}/nginx_sites"

function makeServiceDirs() {
    echo "Make services resources"
    sudo mkdir -p "${ROOT_DIR}"
    sudo mkdir -p "${SERVICE_DIR}"
    sudo mkdir -p "${CONFIG_DIR}"
    echo "-------------------------------"
    echo ""
}

# Конфигурация стенда (resources/nlog.config -> /opt/resources/nlog.config, mount /opt/services/{name}:/opt):
# копия в z-config (оттуда её применяет update-identityservice-idm.sh) и сразу в рабочую папку сервиса —
# иначе до первого запуска update-скрипта портал работает без nlog.config (только console).
# Idempotent: повторный запуск не плодит resources/resources.
function copyResources() {
    echo "Copy resources to config and service folders"
    sudo mkdir -p "${CONFIG_DIR}/resources"
    sudo cp -r "resources/." "${CONFIG_DIR}/resources/"
    sudo mkdir -p "${SERVICE_DIR}/resources"
    sudo cp -r "resources/." "${SERVICE_DIR}/resources/"
    echo "-------------------------------"
    echo ""
}

# Каталоги mount volume (compose): ключи DataProtection (OTECHSERVICE__PERSISTENTKEY=/opt/data-protection-keys)
# и файловые логи NLog (/app/logs). Контейнер работает от uid ${CONTAINERUSER} (пользователь app образа) —
# каталоги и рабочая папка должны принадлежать ему, иначе портал не сможет записать ключи (сессии) и логи.
function makeServiceVolumes() {
    echo "Make volume folders (data-protection-keys, logs) and set owner to ${CONTAINERUSER}"
    sudo mkdir -p "${SERVICE_DIR}/data-protection-keys" "${SERVICE_DIR}/logs"
    sudo chown -R "${CONTAINERUSER}":"${CONTAINERUSER}" "${SERVICE_DIR}"
    # аудит безопасности 01.12.2026 (L5): ключи DataProtection шифруют cookie-сессию и antiforgery — тот, кто их
    # прочитает, подделает сессию с любыми клеймами. Каталог ключей — только владелец (700), прочее — 750/755:
    # было `chmod -R 755` → ключи читались всеми пользователями хоста
    sudo chmod 750 "${SERVICE_DIR}"
    sudo chmod 700 "${SERVICE_DIR}/data-protection-keys"
    sudo find "${SERVICE_DIR}/data-protection-keys" -type f -exec chmod 600 {} + 2>/dev/null || true
    sudo chmod -R u+rwX,g+rX "${SERVICE_DIR}/logs" "${SERVICE_DIR}/resources" 2>/dev/null || true
    echo "-------------------------------"
    echo ""
}

function createServiceUpdateScript() {
    echo "Copy scripts to updates folder"
    sudo chmod +x *sh
    sudo cp "update-${CONTAINERNAME}.sh" "${SCRIPT_DIR}"
    echo "-------------------------------"
    echo ""
}

function copyNginxSiteConfigToConfigFolder() {
    echo "Copy nginx site config to config folder"
    sudo cp "nginx/${CONTAINERNAME}.site" "${SITE_DIR}/${CONTAINERNAME}"
    echo "-------------------------------"
    echo ""
}

function mergeComposeAndEnv() {
    echo "Merge compose.yaml"
    if grep -qE "^[[:space:]]*${CONTAINERNAME}:" "${RULINK_COMPOSE}"; then
        echo "Compose file already contains ${CONTAINERNAME} service. Skipping merge."
    else
        printf '\n' >> "${RULINK_COMPOSE}"
        cat docker-compose.yml >> "${RULINK_COMPOSE}"
        echo "Merged docker-compose.yml into ${RULINK_COMPOSE}"
    fi
    echo "-------------------------------"

    echo "Merge public Account settings"
    if [ -f "envexample" ]; then
        printf '\n' >> "${RULINK_ENV}"
        while IFS= read -r line; do
            case "$line" in
                ''|\#*) continue ;;
            esac
            VARNAME="${line%%=*}"
            if ! grep -q "^${VARNAME}=" "${RULINK_ENV}" 2>/dev/null; then
                printf '%s\n' "${line}" >> "${RULINK_ENV}"
                echo "added ${VARNAME}"
            else
                echo "skip ${VARNAME} (уже есть)"
            fi
        done < "envexample"
    else
        echo ".env file does not exist. Skipping merge."
    fi
    echo "-------------------------------"
}

function checkResultFolders() {
    echo "Check created folders"
    if [ -d "${SERVICE_DIR}" ] && [ -d "${CONFIG_DIR}" ]; then
        echo "Service folders created successfully:"
        echo "Service Folder: ${SERVICE_DIR}"
        echo "Config Folder: ${CONFIG_DIR}"
    else
        echo "Error: Service folders were not created correctly."
        ls -l "${SERVICE_DIR}"
        ls -l "${CONFIG_DIR}"
        exit 1
    fi

    if [ -f "${SCRIPT_DIR}"/update-"${CONTAINERNAME}".sh ]; then
        echo "update-${CONTAINERNAME}.sh created successfully:"
        sudo ls -l "${SCRIPT_DIR}"/update-"${CONTAINERNAME}".sh
    else
        echo "Error: Service update script was not created correctly."
        exit 1
    fi
    echo "-------------------------------"
    echo ""
}

#MAIN SCRIPT EXECUTION
cd "$(dirname "$0")"
source envexample
grep -Fq "proxy_pass http://127.0.0.1:$ACCOUNT_HOST_PORT;" "nginx/${CONTAINERNAME}.site"
listeners=$(ss -H -ltn "sport = :$ACCOUNT_HOST_PORT")
if [[ -n "$listeners" && "$(docker port "$CONTAINERNAME" 8080/tcp 2>/dev/null || true)" != "127.0.0.1:$ACCOUNT_HOST_PORT" ]]; then
    echo "Порт $ACCOUNT_HOST_PORT занят другим сервисом." >&2
    exit 1
fi
# Compose читает этот файл от имени пользователя systemd-сервиса rulink-compose.
grep -Eq '^ACCOUNT_CLIENT_SECRET=.+$' .env
install -o root -g oblakotech-srv -m 0640 .env "${SCRIPT_DIR}/${CONTAINERNAME}.env"
echo "start config ${CONTAINERNAME}"
makeServiceDirs
copyResources
makeServiceVolumes
createServiceUpdateScript
copyNginxSiteConfigToConfigFolder
mergeComposeAndEnv
checkResultFolders
echo "Script completed"
echo ""
echo "Next steps:"
echo "Apply nginx sites: sudo /opt/services/z-config/update-nginx.sh"
echo "Restart compose:   sudo /opt/services/z-config/update-compose.sh"
echo "-------------------------------"
echo ""
