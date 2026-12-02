# Pipelines (GitHub Actions)

As pipelines deste repositório cuidam só do Billing:

- **Aplicação** (`server/`): build, testes e a imagem do Billing no ECR, no repositório `techchallenge-oficina-billing`, criado manualmente.
- **Banco** (`DB/infra`): a tabela DynamoDB do histórico de pagamentos ([ADR-024](../../docs/adr/ADR-024-Historico-de-Pagamentos-no-DynamoDB.md)) e a política IAM dela, anexada ao usuário IAM do Billing criado pelo MANAGEMENT. O banco PostgreSQL `oficina_billing` fica na instância RDS única do MANAGEMENT ([ADR-030](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/docs/adr/ADR-030-Instancia-RDS-Unica-com-Banco-por-Servico.md)), que publica a connection string dele no SSM.
- **Manifests** (`kubernetes/k8s`): namespace `billing`, ConfigMap, Secret, Deployment, Service `NodePort` 30082 e HPA.

A rede, o EKS, o API Gateway (rota `/billing` e a rota pública do webhook do Mercado Pago), o NLB, a instância RDS (com o banco e o usuário do Billing e a connection string no SSM), o Datadog e as filas SQS (com o usuário IAM do Billing e a chave dele no SSM) ficam no repo [MANAGEMENT](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658), que precisa estar de pé antes. O padrão é o mesmo das [pipelines do MANAGEMENT](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/.github/workflows/README.md) e do [OS-SERVICE](https://github.com/GuiToniello/tech-challenge-fase-4-OS-SERVICE-soat16-rm374658/blob/main/.github/workflows/README.md), com menos partes.

```
.github/workflows/
  _build-test.yml   (workflow_call)      - restore, build e testes (com cobertura) da solution .slnx e análise no SonarQube Cloud
  _build-push.yml   (workflow_call)      - docker compose build + push da imagem do Billing no ECR
  _terraform.yml    (workflow_call)      - validate/plan/apply/destroy do DB/infra
  _k8s-apply.yml    (workflow_call)      - kustomize offline (validate) ou kubectl apply -k no EKS (apply)
  bootstrap.yml     (workflow_dispatch)  - sobe o Billing, na ordem
  deploy.yml        (pull_request, push) - PR: valida tudo; push na main: aplica só o que mudou, na ordem
  destroy.yml       (workflow_dispatch)  - remove o namespace e a tabela DynamoDB do Billing
  k8s-apply.yml     (workflow_dispatch)  - reaplica os manifests e reinicia a API
```

**Ordem com os outros repositórios:**
- **Para subir:** Bootstrap do MANAGEMENT → Bootstrap deste repo, a qualquer momento (ele não depende do [OS-SERVICE](https://github.com/GuiToniello/tech-challenge-fase-4-OS-SERVICE-soat16-rm374658) nem do [EXECUTION](https://github.com/GuiToniello/tech-challenge-fase-4-EXECUTION-AND-PRODUCTION-soat16-rm374658), que sobem nesta ordem: OS-SERVICE → EXECUTION) → Deploy do [LAMBDA](https://github.com/GuiToniello/tech-challenge-fase-4-LAMBDA-soat16-rm374658). O MANAGEMENT vem antes também porque cria o banco do Billing (a connection string vem do SSM) e porque o `DB/infra` daqui anexa a política do DynamoDB ao usuário IAM do Billing, criado por ele. Se o MANAGEMENT recriar esse usuário, a política some junto: rode o Bootstrap deste repo de novo.
- **Para derrubar:** Destroy deste repo, do OS-SERVICE, do EXECUTION e do LAMBDA (em qualquer ordem) → Destroy do MANAGEMENT. O Destroy daqui precisa do usuário IAM do Billing (o `DB/infra` o lê), e o banco `oficina_billing` só é apagado junto com a instância, no Destroy do MANAGEMENT.

## 1. Workflows reutilizáveis

### `_build-test.yml`
- `dotnet restore`, `dotnet build -c Release` e `dotnet test -c Release` em `server/TechChallenge.Oficina.Billing.slnx`, com .NET 10.
- Os testes usam banco em memória e mocks (SQS, Resend e DynamoDB), e o SDK do Mercado Pago roda contra um `HttpMessageHandler` falso: não precisam de AWS, banco, Docker nem conta no Mercado Pago.
- **Cobertura e SonarQube Cloud:** o `dotnet test` sempre coleta a cobertura (coverlet, formato OpenCover) em `TestResults/`. Com o secret `SONAR_TOKEN`, o build e os testes rodam entre o `begin` e o `end` do SonarScanner for .NET, e a análise e a cobertura vão para o projeto [`GuiToniello_tech-challenge-fase-4-BILLING-soat16-rm374658`](https://sonarcloud.io/project/overview?id=GuiToniello_tech-challenge-fase-4-BILLING-soat16-rm374658) (organização `guitoniello`), sem os projetos de teste e as `Migrations`. O `GlobalExceptionHandlerMiddleware` fica fora só da cobertura (`sonar.coverage.exclusions`), não da análise: ele apenas transforma as exceções não tratadas em resposta de erro. Sem o secret (ou em PR de fork), os passos do Sonar são pulados. O job não espera o quality gate, e os passos do Sonar têm `continue-on-error`: uma falha no Sonar não reprova o `build-test`. A *Automatic Analysis* do projeto no SonarQube Cloud precisa estar desligada.

### `_build-push.yml`
- Recebe o input `image-tag`; o Bootstrap e o Deploy passam sempre `latest`, a tag dos manifests.
- Falha fora da `main`, confere a variable `ECR_REGISTRY`, faz login no ECR e roda `docker compose build` e `docker compose push` do serviço `billing-api`.

### `_terraform.yml`
- `working-directory`: só `DB/infra`. `command`: `validate`, `plan`, `apply` ou `destroy`.
- Falha em apply/destroy fora da `main`. Terraform 1.15.8, `init` (com `-backend=false` no validate), `fmt -check -recursive` e `validate`; depois, `plan -lock=false` ou `apply`/`destroy -auto-approve -lock-timeout=15m`.
- O `DB/infra` tem, no mesmo state, a tabela DynamoDB do histórico de pagamentos (`dynamodb.tf`) e a política inline `dynamodb-historico-pagamentos` (`iam.tf`), anexada ao usuário IAM `techchallenge-oficina-billing-sqs`. O usuário é lido por data source: sem o MANAGEMENT de pé, o plan falha antes de criar a tabela. Não há RDS, security group nem senha aqui: o banco fica na instância do MANAGEMENT (ADR-030).

| Pasta | State (bucket `terraform-state-soat16`) |
|---|---|
| `DB/infra` | `techchallenge-oficina/fase-4/billing-database.tfstate` |

### `_k8s-apply.yml`
- **validate:** copia `kubernetes/k8s/.env.example` para `.env` e roda `kubectl kustomize kubernetes/k8s`, offline.
- **apply:**
  1. Bloqueio fora da `main` e checkout da ponta da `main`.
  2. Confere `EKS_CLUSTER_NAME`. `MERCADOPAGO_ACCESS_TOKEN` e `RESEND_API_KEY` são opcionais: vazios, só geram um aviso. Depois roda `aws eks update-kubeconfig` (o EKS é do MANAGEMENT).
  3. Descobre o endpoint do API Gateway pelo nome da API (`techchallenge-oficina-api`, criada pelo Bootstrap do MANAGEMENT). Ele muda a cada recriação, por isso não é variable.
  4. Lê do SSM a connection string do banco do Billing (`/techchallenge-oficina/rds/billing/connection-string`, publicada pelo Bootstrap do MANAGEMENT, [ADR-030](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/docs/adr/ADR-030-Instancia-RDS-Unica-com-Banco-por-Servico.md)), mascara a senha e o valor inteiro e cria o `kubernetes/k8s/.env` com `DatabaseSettings__ConnectionString`. É o único parâmetro de banco que este repo lê. Se ele não existir, falha pedindo o Bootstrap do MANAGEMENT.
  5. Acrescenta ao `.env` `MercadoPagoSettings__AccessToken`, `MercadoPagoSettings__NotificationUrl` (`<endpoint do API Gateway>/billing/api/pagamentos/notificacoes`) e `ResendSettings__ApiKey`. Os valores entram por variável de ambiente, para caracteres como `$` nos tokens não serem interpretados.
  6. Lê do SSM a chave do usuário IAM do Billing (`/techchallenge-oficina/sqs/billing/access-key-id` e `/secret-access-key`, criados pelo `SQS/infra` do MANAGEMENT), mascara os valores e os acrescenta ao `.env` como `AWS_ACCESS_KEY_ID` e `AWS_SECRET_ACCESS_KEY`. A mesma chave serve às filas SQS e à tabela DynamoDB do histórico. Se os parâmetros não existirem, falha pedindo o Bootstrap do MANAGEMENT.
  7. `kubectl apply -k kubernetes/k8s` e, se `restart-pods`, `kubectl rollout restart` no namespace `billing`.
- O Secret `billing-api-secrets` não tem hash no nome: trocar a senha do banco, a chave do usuário IAM, o token do Mercado Pago ou a chave do Resend só chega aos pods com restart.

## 2. `bootstrap.yml`

- **Gatilho:** `workflow_dispatch`, a partir da `main`.
- **Jobs, nesta ordem:** `build-test` → `terraform-db` (tabela DynamoDB e política IAM) → `build-push` → `k8s-apply` (com restart).
- Use na primeira criação, para recriar o Billing depois de um Destroy (deste repo ou do MANAGEMENT), para reaplicar a política do DynamoDB depois que o MANAGEMENT recriar o usuário IAM do Billing ou para reaplicar a HEAD da `main`.

## 3. `deploy.yml`

| Evento | Jobs | Observação |
|---|---|---|
| `pull_request` → `main` | `build-test`, `validate-db`, `validate-k8s` | **Checks obrigatórios.** Não usam AWS |
| | `plan-db` | Informativo. Precisa do MANAGEMENT de pé (o `DB/infra` lê o usuário IAM do Billing). Pulado em PR de fork |
| `push` na `main` | `build-test` e `changes` (`dorny/paths-filter`) | Filtros: `app` (`server/**`, `docker-compose.yml`, `_build-test.yml` e `_build-push.yml`), `db` (`DB/infra/**` e `_terraform.yml`) e `k8s` (`kubernetes/k8s/**` e `_k8s-apply.yml`) |
| | `apply-db` | Se `db` mudou |
| | `build-push` | Se `app` mudou. Espera os testes e o DB |
| | `apply-k8s` (com restart) | Se qualquer parte mudou (imagem nova, manifests ou `DB/infra`). Todo apply relê a connection string do SSM |

- **O PR não usa filtro de paths**, para os checks obrigatórios não ficarem *pending* em PRs só de documentação.
- Os pushes na `main` rodam um de cada vez, na ordem; num PR, um run novo cancela o anterior.
- **Custo:** o primeiro push na `main` marca todos os arquivos como alterados e aplica tudo. Este repo não tem RDS próprio (o banco fica na instância do MANAGEMENT, ADR-030): se os secrets da AWS já estiverem configurados, o `DB/infra` cria só a tabela DynamoDB, sob demanda e sem custo fixo; sem eles, os applies falham na credencial e não criam nada. Com o MANAGEMENT desligado, o `apply-db` falha no plan (não há o usuário IAM do Billing), sem criar a tabela, e o `apply-k8s` falha, porque não há cluster.
- **Não use "Re-run" em um Deploy antigo:** ele publicaria `latest` de um commit antigo. Para reaplicar a HEAD, use o Bootstrap.

## 4. `destroy.yml`

- **Gatilho:** `workflow_dispatch` com o input obrigatório `confirm`.

| Job | Quando roda | O que faz |
|---|---|---|
| `reject` | `confirm` ≠ `destroy` ou branch ≠ `main` | **Falha** com erro, em vez de terminar verde sem ter destruído nada |
| `gate` | `confirm` = `destroy` na `main` | `environment: destroy`: aprovação manual |
| `k8s-delete` | depois do `gate` | Se o cluster do MANAGEMENT existir, apaga o namespace `billing` (e tudo dentro dele); se não existir, só avisa |
| `terraform-destroy-db` | depois do `k8s-delete` | Destroy do `DB/infra`: tabela DynamoDB e política IAM. **O histórico de pagamentos é perdido.** O banco `oficina_billing` (orçamentos e pagamentos) não é apagado: ele fica na instância RDS do MANAGEMENT até o Destroy do MANAGEMENT |

- Rode **antes** do Destroy do MANAGEMENT: o `DB/infra` lê o usuário IAM do Billing, criado por ele, onde está a política da tabela DynamoDB.
- Configure o environment `destroy` antes do primeiro uso, com *Required reviewers* e *Deployment branches* restrito a `main`.

## 5. `k8s-apply.yml`

- **Gatilho:** `workflow_dispatch`, com o input `restart-pods` (padrão `true`).
- **Quando usar:**
  - depois de criar ou trocar os secrets `MERCADOPAGO_ACCESS_TOKEN` ou `RESEND_API_KEY`;
  - depois que o MANAGEMENT recriar as filas e a chave do usuário IAM do Billing ou o API Gateway (a URL de notificação do Mercado Pago muda);
  - depois que o MANAGEMENT recriar a senha do banco do Billing (a connection string vem do SSM, publicada pelo Bootstrap dele);
  - depois de ligar ou desligar o Datadog no MANAGEMENT, ou para reiniciar a API.
- **Se o MANAGEMENT recriar o próprio usuário IAM do Billing**, use o Bootstrap: a política do DynamoDB precisa ser aplicada de novo no usuário novo.

---

## Secrets e Variables

Configure em **Settings → Secrets and variables → Actions**, no nível do repositório:

| Nome | Tipo | Uso |
|---|---|---|
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | Secret | Todos os jobs que acessam a AWS (o mesmo usuário IAM `terraform` do MANAGEMENT) |
| `MERCADOPAGO_ACCESS_TOKEN` | Secret (opcional) | `_k8s-apply.yml` → `MercadoPagoSettings__AccessToken`. Vazio, o Billing roda no modo simulado. Para testar sem dinheiro real, use o Access Token das credenciais de teste (`APP_USR-...`) |
| `RESEND_API_KEY` | Secret (opcional) | `_k8s-apply.yml` → `ResendSettings__ApiKey`. Vazio, o envio do orçamento por e-mail responde 400 |
| `SONAR_TOKEN` | Secret (opcional) | `_build-test.yml`: análise no SonarQube Cloud (organização `guitoniello`). Vazio, o build e os testes rodam sem a análise |
| `AWS_REGION` | Variable | Todos (`us-east-1`) |
| `ECR_REGISTRY` | Variable | `_build-push.yml` (`903936907231.dkr.ecr.us-east-1.amazonaws.com`) |
| `EKS_CLUSTER_NAME` | Variable | `_k8s-apply.yml` e `destroy.yml` (`techchallenge-oficina-eks`) |

Não são mais usados desde a [ADR-030](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/docs/adr/ADR-030-Instancia-RDS-Unica-com-Banco-por-Servico.md) (o banco fica na instância RDS do MANAGEMENT): o secret `RDS_PASSWORD` e as variables `RDS_INSTANCE_IDENTIFIER`, `RDS_DATABASE` e `RDS_USERNAME`. Podem ser apagados das configurações do repositório.

Não há secret para o banco, o SQS, o DynamoDB nem o Datadog: a connection string do banco e a chave do usuário IAM do Billing (filas e tabela) vêm do SSM, e o Datadog é configurado no MANAGEMENT. A URL de notificação do Mercado Pago também não é configurada: o `_k8s-apply.yml` a monta com o endpoint do API Gateway.

**Permissões IAM do usuário `terraform`:** as mesmas usadas pelo MANAGEMENT. O state fica em `techchallenge-oficina/fase-4/billing-database.tfstate`, coberto pela permissão em `techchallenge-oficina/fase-4/*`, e o push no ECR usa a permissão em `repository/techchallenge-oficina-*`. O `DB/infra` também lê o usuário do Billing e cria e apaga a tabela DynamoDB e a política inline dele: precisa de permissões no DynamoDB, de `iam:GetUser` e de `iam:PutUserPolicy` (com `iam:GetUserPolicy` e `iam:DeleteUserPolicy`); hoje o usuário é administrador. O apply dos manifests também lê os parâmetros do SSM (`ssm:GetParameter`: a connection string do banco e a chave do usuário IAM) e consulta o API Gateway pelo nome.

**Environment `destroy`** (Settings → Environments): crie antes do primeiro Destroy, com *Required reviewers* e *Deployment branches* restrito a `main`.

**Proteção da `main`** (Settings → Rules → Rulesets): exija Pull Request e os checks abaixo, que aparecem na lista depois que o primeiro PR roda.
- `build-test / build-test`
- `validate-db / terraform`
- `validate-k8s / kubectl`

Os callers passam os secrets aos workflows reutilizáveis com `secrets: inherit` (o `_build-test.yml` usa só o `SONAR_TOKEN`), e todos os workflows declaram `permissions: contents: read`.

**Actions de terceiros fixadas pelo SHA:** `aws-actions/*`, `azure/setup-kubectl`, `hashicorp/setup-terraform` e `dorny/paths-filter` são referenciadas pelo SHA completo do commit, com a versão num comentário (`@<sha> # v6.3.2`), como pede a regra `githubactions:S7637` do SonarQube Cloud. Uma tag como `v6` pode ser movida para outro código, que rodaria com as credenciais da AWS. As `actions/*`, da própria GitHub, ficam pela tag. Para atualizar, troque o SHA e o comentário pelos da versão nova: `git ls-remote --tags https://github.com/<dono>/<action>` mostra o commit de cada tag (numa tag anotada, a linha terminada em `^{}`).
