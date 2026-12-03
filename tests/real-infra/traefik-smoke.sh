#!/bin/sh
set -eu
EASYCOB_TEST_CERT_DIR=$(mktemp -d)
export EASYCOB_TEST_CERT_DIR
cleanup() {
  docker compose -p easycob-traefik-test -f tests/real-infra/traefik-compose.yaml down >/dev/null
  rm -rf "$EASYCOB_TEST_CERT_DIR"
}
trap cleanup EXIT
openssl req -x509 -newkey rsa:2048 -nodes -keyout "$EASYCOB_TEST_CERT_DIR/key.pem" -out "$EASYCOB_TEST_CERT_DIR/cert.pem" -days 1 -subj /CN=easycob.test -addext subjectAltName=DNS:easycob.test >/dev/null 2>&1
chmod 755 "$EASYCOB_TEST_CERT_DIR"
chmod 644 "$EASYCOB_TEST_CERT_DIR/key.pem"
docker compose -p easycob-traefik-test -f tests/real-infra/traefik-compose.yaml up -d --wait
for attempt in $(seq 1 30); do
  if curl --noproxy '*' --resolve easycob.test:29443:127.0.0.1 --cacert "$EASYCOB_TEST_CERT_DIR/cert.pem" -fsS https://easycob.test:29443/webhooks/whatsapp >"$EASYCOB_TEST_CERT_DIR/response"; then break; fi
  sleep 1
done
grep -q 'Host: api' "$EASYCOB_TEST_CERT_DIR/response"
code=$(curl --noproxy '*' --resolve easycob.test:29443:127.0.0.1 --cacert "$EASYCOB_TEST_CERT_DIR/cert.pem" -s -o /dev/null -w '%{http_code}' https://easycob.test:29443/not-webhook)
test "$code" = 404
for attempt in $(seq 1 35); do
  curl --noproxy '*' --resolve easycob.test:29443:127.0.0.1 --cacert "$EASYCOB_TEST_CERT_DIR/cert.pem" -s -o /dev/null -w '%{http_code}' https://easycob.test:29443/webhooks/whatsapp >"$EASYCOB_TEST_CERT_DIR/status-$attempt" &
done
wait
limited=$(grep -l '^429$' "$EASYCOB_TEST_CERT_DIR"/status-* | wc -l)
test "$limited" -gt 0
printf 'HTTPS e Host de backend validados; rota alheia 404; %s respostas 429.\n' "$limited"
