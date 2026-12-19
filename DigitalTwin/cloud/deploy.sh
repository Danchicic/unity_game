#!/usr/bin/env bash
# Развёртывание облачной части двойника в Yandex Cloud (yc CLI). НЕ запускается автоматически.
# Требуется: yc init (каталог выбран), права editor на каталог. Запуск: bash cloud/deploy.sh
# Переменные можно переопределить: FOLDER_ID, BUCKET, NAME, TOKEN.
set -euo pipefail
cd "$(dirname "$0")"

NAME="${NAME:-village-twin}"
FOLDER_ID="${FOLDER_ID:-$(yc config get folder-id)}"
BUCKET="${BUCKET:-village-twin-$FOLDER_ID}"
TOKEN="${TOKEN:-$(python3 -c 'import secrets; print(secrets.token_urlsafe(18))')}"

echo "1. Сервисный аккаунт $NAME-sa: чтение/запись бакета и вызов функции"
SA_ID=$(yc iam service-account get "$NAME-sa" --format json 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])' \
  || yc iam service-account create --name "$NAME-sa" --format json | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])')
for role in storage.editor functions.functionInvoker lockbox.payloadViewer; do
  yc resource-manager folder add-access-binding "$FOLDER_ID" --role "$role" --subject "serviceAccount:$SA_ID" >/dev/null || true
done

echo "2. Бакет $BUCKET (данные twin/*.json и панель panel/*)"
yc storage bucket create --name "$BUCKET" --default-storage-class standard --max-size 1073741824 >/dev/null 2>&1 || true

echo "3. Статический ключ доступа к Object Storage → секрет Lockbox (в код и сборку ключи не попадают)"
if ! yc lockbox secret get "$NAME-s3" >/dev/null 2>&1; then
  KEY_JSON=$(yc iam access-key create --service-account-id "$SA_ID" --format json)
  KEY_ID=$(echo "$KEY_JSON" | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_key"]["key_id"])')
  SECRET=$(echo "$KEY_JSON" | python3 -c 'import json,sys; print(json.load(sys.stdin)["secret"])')
  yc lockbox secret create --name "$NAME-s3" \
    --payload "[{'key':'key_id','text_value':'$KEY_ID'},{'key':'secret','text_value':'$SECRET'}]" >/dev/null
fi

echo "4. Функция: архив = cloud/index.py + общий twin_core.py + requirements.txt"
BUILD=$(mktemp -d)
cp index.py requirements.txt "$BUILD/"
cp ../twin_core.py "$BUILD/"
(cd "$BUILD" && zip -q -r function.zip index.py twin_core.py requirements.txt)
yc serverless function get "$NAME" >/dev/null 2>&1 || yc serverless function create --name "$NAME" >/dev/null
yc serverless function version create \
  --function-name "$NAME" \
  --runtime python312 \
  --entrypoint index.handler \
  --memory 256m \
  --execution-timeout 10s \
  --source-path "$BUILD/function.zip" \
  --service-account-id "$SA_ID" \
  --environment TWIN_BUCKET="$BUCKET",TWIN_TOKEN="$TOKEN" \
  --secret name="$NAME-s3",key=key_id,environment-variable=AWS_ACCESS_KEY_ID \
  --secret name="$NAME-s3",key=secret,environment-variable=AWS_SECRET_ACCESS_KEY
FUNCTION_ID=$(yc serverless function get "$NAME" --format json | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])')

echo "5. Функция-таймер (отчёт и алерты раз в 10 минут) — та же сборка, точка входа index.timer_handler"
yc serverless function get "$NAME-timer" >/dev/null 2>&1 || yc serverless function create --name "$NAME-timer" >/dev/null
yc serverless function version create \
  --function-name "$NAME-timer" --runtime python312 --entrypoint index.timer_handler \
  --memory 128m --execution-timeout 30s --source-path "$BUILD/function.zip" \
  --service-account-id "$SA_ID" --environment TWIN_BUCKET="$BUCKET" \
  --secret name="$NAME-s3",key=key_id,environment-variable=AWS_ACCESS_KEY_ID \
  --secret name="$NAME-s3",key=secret,environment-variable=AWS_SECRET_ACCESS_KEY
yc serverless trigger create timer --name "$NAME-report" --cron-expression '0/10 * ? * * *' \
  --invoke-function-name "$NAME-timer" --invoke-function-service-account-id "$SA_ID" >/dev/null 2>&1 || true

echo "6. Веб-панель → бакет (panel/*)"
for f in ../panel/*; do
  case "$f" in
    *.html) ct="text/html; charset=utf-8" ;;
    *.css)  ct="text/css; charset=utf-8" ;;
    *.js)   ct="application/javascript; charset=utf-8" ;;
    *)      ct="application/octet-stream" ;;
  esac
  yc storage s3api put-object --bucket "$BUCKET" --key "panel/$(basename "$f")" --body "$f" --content-type "$ct" >/dev/null
done

echo "7. API Gateway: /api/* → функция, остальное → панель"
SPEC="$BUILD/gateway.yaml"
sed -e "s/\${FUNCTION_ID}/$FUNCTION_ID/g" -e "s/\${SA_ID}/$SA_ID/g" -e "s/\${BUCKET}/$BUCKET/g" api-gateway.yaml > "$SPEC"
if yc serverless api-gateway get "$NAME" >/dev/null 2>&1; then
  yc serverless api-gateway update "$NAME" --spec "$SPEC" >/dev/null
else
  yc serverless api-gateway create --name "$NAME" --spec "$SPEC" >/dev/null
fi
DOMAIN=$(yc serverless api-gateway get "$NAME" --format json | python3 -c 'import json,sys; print(json.load(sys.stdin)["domain"])')

cat <<INFO

Готово.
  Панель:  https://$DOMAIN/?token=$TOKEN
  API:     https://$DOMAIN/api/health
Сцена (рядом с проектом Unity или сборкой) — файл twin.json:
  {"url": "https://$DOMAIN", "token": "$TOKEN"}
INFO
rm -rf "$BUILD"
