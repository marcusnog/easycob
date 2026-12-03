# Teste isolado de PostgreSQL e fila

O Compose deste diretório usa portas locais 25432 e 29324 e credenciais descartáveis. Não usa volumes nem serviços da homologação; execute apenas quando essas portas estiverem livres.

```sh
docker compose -p easycob-infra-test -f tests/real-infra/compose.yaml up -d --wait
EASYCOB_TEST_POSTGRES='Host=localhost;Port=25432;Database=easycob_test;Username=postgres;Password=local-test-only' \
EASYCOB_TEST_SQS='http://localhost:29324' \
dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~RealQueueTests
docker compose -p easycob-infra-test -f tests/real-infra/compose.yaml down
```

Os testes cancelam o consumidor enquanto aguarda um bloqueio e encerram outro processo descartável após o INSERT na inbox e antes do commit, com sincronização por bloqueio no PostgreSQL; então verificam o rollback, a reentrega e uma única atualização de saldo. Testam também duplicatas simultâneas, rejeição permanente sem bloquear outro alerta, receptor HTTP simulado indisponível e resposta perdida com a mesma chave de idempotência. Não comprovam entrega da Meta nem geração de contratos.

Com Python 3 e PyYAML instalados, `python3 tests/real-infra/check_ingress.py` verifica os recursos e parâmetros do ingress. É uma verificação estrutural, sem executar Traefik ou validar um certificado.

`sh tests/real-infra/traefik-smoke.sh` inicia Traefik e um backend descartáveis, gera um certificado de teste e valida HTTPS, rota exata, Host do backend e 429. A configuração usa o provedor de arquivo com as mesmas regras e limites, não testa o controlador Kubernetes nem o certificado da VPS.
