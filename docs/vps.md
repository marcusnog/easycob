# Operação do EasyCob na VPS

A instalação fica em `/opt/easycob`. O diretório pertence ao root e tem permissão 0700. O arquivo `.env` tem permissão 0600. Os bancos e a fila usam volumes nomeados do projeto Compose `easycob`. Somente a web e as rotas públicas do realm de autenticação passam pelo Traefik.

## Primeira instalação

Use uma cópia do repositório separada do diretório de operação. A VPS precisa de Docker com Compose, K3s com Traefik, cert-manager, envsubst e Python com requests. Aponte um nome DNS para a VPS e identifique o endereço privado da máquina alcançável pelo Traefik. Na instalação atual é o endereço de `cni0`.

Na raiz do repositório, defina `PUBLIC_HOST`, `INGRESS_IP` e `IMAGE_TAG` no shell. Use uma tag nova para cada revisão implantada. O exemplo gera os segredos somente durante a primeira instalação.

```bash
set -eu
umask 077
install -d -m 700 /opt/easycob
for app in api web worker; do
  docker build -t "easycob/$app:$IMAGE_TAG" -f "apps/$app/Dockerfile" .
done
install -m 600 deploy/vps/compose.yaml deploy/vps/bootstrap-owner.py /opt/easycob/
install -m 644 deploy/vps/{roles.sql,elasticmq.conf,easycob-realm.json} /opt/easycob/
export PUBLIC_HOST INGRESS_IP
envsubst '${PUBLIC_HOST} ${INGRESS_IP}' <deploy/vps/ingress.yaml.in >/opt/easycob/ingress-current.yaml
cd /opt/easycob
if [ ! -e .env ]; then
  for key in PG_ADMIN PG_API PG_WORKER KC_DB_PASSWORD KC_ADMIN_PASSWORD; do
    printf '%s=%s\n' "$key" "$(openssl rand -hex 32)"
  done >.env
  printf 'WEB_ORIGIN=https://%s\nINGRESS_IP=%s\nIMAGE_TAG=%s\n' "$PUBLIC_HOST" "$INGRESS_IP" "$IMAGE_TAG" >>.env
fi
docker compose run --rm --no-deps --user 0 --entrypoint chown queue 999:999 /data
k3s kubectl apply -f ingress-current.yaml
docker compose up -d
```

Quando o certificado e o realm responderem, execute `python3 bootstrap-owner.py responsavel 'EasyCob'` no diretório de operação. O script cria a empresa e um usuário Owner com troca obrigatória de senha. O arquivo `primeiro-acesso-responsavel.json` contém a senha temporária e pode ser removido depois da troca. O endpoint administrativo do Keycloak é acessível pela rede privada da VPS.

## Atualização e verificação

O ingress versionado encaminha somente `/webhooks/whatsapp` para a API, com TLS e limite na borda; a integração continua desativada até configurar segredos e destino autorizados. `ALERTS_FAILURE_URL` e `ALERTS_SECRET` no `.env` da VPS configuram um receptor HTTPS controlado e seu token Bearer; o worker envia apenas IDs e código da falha terminal. O alerta é salvo na outbox junto com a falha e repetido após falha do receptor ou reinício; uma resposta perdida pode causar duplicação e o receptor deve deduplicar pelo cabeçalho `Idempotency-Key`. Sem receptor configurado, os alertas permanecem pendentes. Respostas 4xx, exceto 408 e 429, movem o registro para o tipo `messaging.failure-alert.rejected.v1` sem marcá-lo publicado e geram log de erro com o identificador; após corrigir a causa, um operador pode restaurar esse registro ao tipo `messaging.failure-alert.v1` para reenvio com a mesma chave. Falhas transitórias persistentes do alerta mais antigo ainda podem atrasar os seguintes.

Construa as três imagens com uma nova tag, instale os arquivos de configuração correspondentes e atualize `IMAGE_TAG` no `.env`. Execute `docker compose up -d`. O serviço `migrate` deve sair com código zero antes da inicialização da API e do worker. A importação inicial do realm preserva um realm já existente. Atualize o realm existente pela API administrativa quando uma revisão alterar mapeamentos ou callbacks.

```bash
docker compose ps -a
docker compose exec -T web node -e "fetch('http://api:8080/health/ready').then(async r=>{console.log(r.status,await r.text());process.exitCode=r.ok?0:1})"
curl -fsS "https://$PUBLIC_HOST/realms/easycob/.well-known/openid-configuration" >/dev/null
curl -fsS "https://$PUBLIC_HOST/login" >/dev/null
```

Valide login, criação de uma cobrança e baixa com uma conta em empresa de teste. Confira a projeção diária e os eventos processados pelo worker. Para voltar a uma versão compatível com o esquema, restaure a tag anterior e aplique o Compose. Para migrations incompatíveis, use um backup verificado. Preserve os bancos do EasyCob e Keycloak, o volume da fila e os segredos ao preparar o backup externo.
