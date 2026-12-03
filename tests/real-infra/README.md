# Teste isolado de PostgreSQL e fila

O Compose deste diretório usa portas locais 25432 e 29324 e credenciais descartáveis. Não usa volumes nem serviços da homologação; execute apenas quando essas portas estiverem livres.

```sh
docker compose -p easycob-infra-test -f tests/real-infra/compose.yaml up -d --wait
EASYCOB_TEST_POSTGRES='Host=localhost;Port=25432;Database=easycob_test;Username=postgres;Password=local-test-only' \
EASYCOB_TEST_SQS='http://localhost:29324' \
dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~RealQueueTests
docker compose -p easycob-infra-test -f tests/real-infra/compose.yaml down
```

O teste publica duplicatas na fila, processa duas entregas simultaneamente e recria o consumidor antes de reenviar o evento. Ele verifica inbox e saldo no PostgreSQL; não comprova entrega da Meta, geração de contratos ou recuperação após a queda de um processo no meio de uma transação.
