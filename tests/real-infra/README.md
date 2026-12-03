# Teste isolado de PostgreSQL e fila

O Compose deste diretório usa portas locais 25432 e 29324 e credenciais descartáveis. Não usa volumes nem serviços da homologação; execute apenas quando essas portas estiverem livres.

```sh
docker compose -p easycob-infra-test -f tests/real-infra/compose.yaml up -d --wait
EASYCOB_TEST_POSTGRES='Host=localhost;Port=25432;Database=easycob_test;Username=postgres;Password=local-test-only' \
EASYCOB_TEST_SQS='http://localhost:29324' \
dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~RealQueueTests
docker compose -p easycob-infra-test -f tests/real-infra/compose.yaml down
```

O teste cancela o consumidor enquanto aguarda um bloqueio dentro da transação, devolve a entrega à fila, processa duplicatas simultaneamente e recria o consumidor antes de reenviar o evento. Ele verifica inbox e saldo no PostgreSQL e testa um receptor HTTP simulado indisponível e uma resposta perdida com a mesma chave de idempotência; o cancelamento não equivale a matar o processo após gravar dados antes do commit. Não comprova entrega da Meta nem geração de contratos.

Com Python 3 e PyYAML instalados, `python3 tests/real-infra/check_ingress.py` verifica os recursos e parâmetros do ingress. É uma verificação estrutural, sem executar Traefik ou validar um certificado.
