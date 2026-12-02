# Pipelines (GitHub Actions)

As pipelines deste repositório cuidam só do OS Service:

- **Aplicação** (`server/`): build, testes e a imagem do OS Service no ECR, no repositório `techchallenge-oficina-os-service`, criado manualmente.
- **Banco** (`DB/infra`): a tabela DynamoDB do histórico da saga ([ADR-026](../../docs/adr/ADR-026-Historico-da-Saga-no-DynamoDB.md)) e a política IAM dela, anexada ao usuário IAM do OS Service criado pelo MANAGEMENT. O banco PostgreSQL `oficina_os` fica na instância RDS única do MANAGEMENT ([ADR-030](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/docs/adr/ADR-030-Instancia-RDS-Unica-com-Banco-por-Servico.md)).
- **Manifests** (`kubernetes/k8s`): namespace `os-service`, ConfigMap, Secret, Deployment, Service `NodePort` 30081 e HPA.

A rede, o EKS, o API Gateway (rota `/os`), o NLB, o Datadog, a instância RDS (com o banco deste serviço e a connection string dele no SSM) e as filas SQS (com o usuário IAM do OS Service e a chave dele no SSM) ficam no repo [MANAGEMENT](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658), que precisa estar de pé antes. O padrão é o mesmo das [pipelines do MANAGEMENT](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/.github/workflows/README.md), com menos partes.

```
.github/workflows/
  _build-test.yml   (workflow_call)      - restore, build e testes (com cobertura) da solution .slnx e análise no SonarQube Cloud
  _build-push.yml   (workflow_call)      - docker compose build + push da imagem do OS Service no ECR
  _terraform.yml    (workflow_call)      - validate/plan/apply/destroy do DB/infra
  _k8s-apply.yml    (workflow_call)      - kustomize offline (validate) ou kubectl apply -k no EKS (apply)
  bootstrap.yml     (workflow_dispatch)  - sobe o OS Service, na ordem
  deploy.yml        (pull_request, push) - PR: valida tudo; push na main: aplica só o que mudou, na ordem
  destroy.yml       (workflow_dispatch)  - remove o namespace e a tabela DynamoDB do OS Service
  k8s-apply.yml     (workflow_dispatch)  - reaplica os manifests e reinicia a API
```

**Ordem com os outros repositórios:**
- **Para subir:** Bootstrap do MANAGEMENT → Bootstrap deste repo → Bootstrap do [EXECUTION](https://github.com/GuiToniello/tech-challenge-fase-4-EXECUTION-AND-PRODUCTION-soat16-rm374658) (este serviço precisa consumir `DiagnosticoIniciado` e `ExecucaoFinalizada` antes de o Execução e Produção publicá-los), com o do [BILLING](https://github.com/GuiToniello/tech-challenge-fase-4-BILLING-soat16-rm374658) a qualquer momento depois do MANAGEMENT → Deploy do [LAMBDA](https://github.com/GuiToniello/tech-challenge-fase-4-LAMBDA-soat16-rm374658). O MANAGEMENT vem antes também porque cria o banco deste serviço, na instância RDS única, e o usuário IAM do OS Service, ao qual o `DB/infra` daqui anexa a política do DynamoDB. Se o MANAGEMENT recriar esse usuário, a política some junto: rode o Bootstrap deste repo de novo (o Deploy só reaplica o `DB/infra` quando os arquivos dele mudam).
- **Para derrubar:** Destroy deste repo, do BILLING, do EXECUTION e do LAMBDA, em qualquer ordem → Destroy do MANAGEMENT, que apaga a instância RDS com o banco `oficina_os`. O Destroy deste repo vem antes porque o `DB/infra` daqui lê o usuário IAM do OS Service, que sai no Destroy do MANAGEMENT.

## 1. Workflows reutilizáveis

### `_build-test.yml`
- `dotnet restore`, `dotnet build -c Release` e `dotnet test -c Release` em `server/TechChallenge.Oficina.OsService.slnx`, com .NET 10.
- Os testes usam banco em memória e mocks (SQS e DynamoDB): não precisam de AWS, banco nem Docker.
- **Cobertura e SonarQube Cloud:** o `dotnet test` sempre coleta a cobertura (coverlet, formato OpenCover) em `TestResults/`. Com o secret `SONAR_TOKEN`, o build e os testes rodam entre o `begin` e o `end` do SonarScanner for .NET, e a análise e a cobertura vão para o projeto [`GuiToniello_tech-challenge-fase-4-OS-SERVICE-soat16-rm374658`](https://sonarcloud.io/project/overview?id=GuiToniello_tech-challenge-fase-4-OS-SERVICE-soat16-rm374658) (organização `guitoniello`), sem os projetos de teste e as `Migrations`. O `GlobalExceptionHandlerMiddleware` fica fora só da cobertura (`sonar.coverage.exclusions`), não da análise: ele apenas transforma as exceções não tratadas em resposta de erro. Sem o secret (ou em PR de fork), os passos do Sonar são pulados. O job não espera o quality gate, e os passos do Sonar têm `continue-on-error`: uma falha no Sonar não reprova o `build-test`. A *Automatic Analysis* do projeto no SonarQube Cloud precisa estar desligada.

### `_build-push.yml`
- Recebe o input `image-tag`; o Bootstrap e o Deploy passam sempre `latest`, a tag dos manifests.
- Falha fora da `main`, confere a variable `ECR_REGISTRY`, faz login no ECR e roda `docker compose build` e `docker compose push` do serviço `os-service-api`.

### `_terraform.yml`
- `working-directory`: só `DB/infra`. `command`: `validate`, `plan`, `apply` ou `destroy`.
- Falha em apply/destroy fora da `main`. Terraform 1.15.8, `init` (com `-backend=false` no validate), `fmt -check -recursive` e `validate`; depois, `plan -lock=false` ou `apply`/`destroy -auto-approve -lock-timeout=15m`.
- Não recebe secret além da credencial da AWS: o `DB/infra` não tem variáveis sensíveis.
- O `DB/infra` tem, no mesmo state, a tabela DynamoDB do histórico da saga (`dynamodb.tf`) e a política inline `dynamodb-historico-saga` (`iam.tf`), anexada ao usuário IAM `techchallenge-oficina-os-service-sqs`, lido por data source: sem o MANAGEMENT de pé, o `plan` falha antes de criar a tabela. Desde a [ADR-030](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/docs/adr/ADR-030-Instancia-RDS-Unica-com-Banco-por-Servico.md), ele não cria mais RDS nem security group.

| Pasta | State (bucket `terraform-state-soat16`) |
|---|---|
| `DB/infra` | `techchallenge-oficina/fase-4/os-service-database.tfstate` |

### `_k8s-apply.yml`
- **validate:** copia `kubernetes/k8s/.env.example` para `.env` e roda `kubectl kustomize kubernetes/k8s`, offline.
- **apply:**
  1. Bloqueio fora da `main` e checkout da ponta da `main`.
  2. Confere a variable `EKS_CLUSTER_NAME` e roda `aws eks update-kubeconfig` (o EKS é do MANAGEMENT).
  3. Lê do SSM a connection string do banco deste serviço (`/techchallenge-oficina/rds/os-service/connection-string`, publicada pelo `DB/infra` do MANAGEMENT), mascara a senha e o valor e gera o `kubernetes/k8s/.env` com `DatabaseSettings__ConnectionString`. Se o parâmetro não existir, falha pedindo o Bootstrap do MANAGEMENT.
  4. Lê do SSM a chave do usuário IAM do OS Service (`/techchallenge-oficina/sqs/os-service/access-key-id` e `/secret-access-key`, criados pelo `SQS/infra` do MANAGEMENT), mascara os valores e os acrescenta ao `.env` como `AWS_ACCESS_KEY_ID` e `AWS_SECRET_ACCESS_KEY`. A mesma chave serve às filas SQS e à tabela DynamoDB do histórico da saga (no log, é o passo "Adicionar a chave do usuário IAM do OS Service (SQS e DynamoDB) ao kubernetes/k8s/.env"). Se os parâmetros não existirem, falha pedindo o Bootstrap do MANAGEMENT.
  5. `kubectl apply -k kubernetes/k8s` e, se `restart-pods`, `kubectl rollout restart` no namespace `os-service`.
- O Secret `os-service-api-secrets` não tem hash no nome: trocar a senha ou a chave do usuário IAM só chega aos pods com restart.

## 2. `bootstrap.yml`

- **Gatilho:** `workflow_dispatch`, a partir da `main`.
- **Jobs, nesta ordem:** `build-test` → `terraform-db` (tabela DynamoDB e política IAM) → `build-push` → `k8s-apply` (com restart).
- Use na primeira criação, para recriar o OS Service depois de um Destroy (deste repo ou do MANAGEMENT), para reaplicar a política do DynamoDB depois que o MANAGEMENT recriar o usuário IAM do OS Service ou para reaplicar a HEAD da `main`.

## 3. `deploy.yml`

| Evento | Jobs | Observação |
|---|---|---|
| `pull_request` → `main` | `build-test`, `validate-db`, `validate-k8s` | **Checks obrigatórios.** Não usam AWS |
| | `plan-db` | Informativo. Precisa do MANAGEMENT de pé (o `DB/infra` lê o usuário IAM do OS Service, criado por ele). Pulado em PR de fork |
| `push` na `main` | `build-test` e `changes` (`dorny/paths-filter`) | Filtros: `app` (`server/**`, `docker-compose.yml`), `db` (`DB/infra/**`) e `k8s` (`kubernetes/k8s/**`), cada um com o workflow reutilizável correspondente |
| | `apply-db` | Se `db` mudou |
| | `build-push` | Se `app` mudou. Espera os testes e o DB |
| | `apply-k8s` (com restart) | Se qualquer parte mudou (imagem nova, manifests ou `DB/infra`) |

- **O PR não usa filtro de paths**, para os checks obrigatórios não ficarem *pending* em PRs só de documentação.
- **Custo:** este repo não tem RDS próprio (o banco fica na instância do MANAGEMENT, ADR-030), e a tabela DynamoDB é sob demanda. O primeiro push na `main` marca todos os arquivos como alterados e aplica tudo; sem os secrets da AWS, os applies falham na credencial e não criam nada. Com o MANAGEMENT desligado, o `apply-db` falha no `plan` (não há o usuário IAM do OS Service), antes de criar a tabela, e o `apply-k8s` falha porque não há cluster.
- **Não use "Re-run" em um Deploy antigo:** ele publicaria `latest` de um commit antigo. Para reaplicar a HEAD, use o Bootstrap.
- O `apply-db` só roda quando o `DB/infra` muda. Se o MANAGEMENT recriar o usuário IAM do OS Service, a política do DynamoDB só volta com o Bootstrap.

## 4. `destroy.yml`

- **Gatilho:** `workflow_dispatch` com o input obrigatório `confirm`.

| Job | Quando roda | O que faz |
|---|---|---|
| `reject` | `confirm` ≠ `destroy` ou branch ≠ `main` | **Falha** com erro, em vez de terminar verde sem ter destruído nada |
| `gate` | `confirm` = `destroy` na `main` | `environment: destroy`: aprovação manual |
| `k8s-delete` | depois do `gate` | Se o cluster do MANAGEMENT existir, apaga o namespace `os-service` (e tudo dentro dele); se não existir, só avisa |
| `terraform-destroy-db` | depois do `k8s-delete` | Destroy do `DB/infra`: tabela DynamoDB e política IAM. **O histórico da saga é perdido.** O banco `oficina_os` (dados das OS) não sai aqui: fica na instância RDS do MANAGEMENT até o Destroy de lá |

- Rode **antes** do Destroy do MANAGEMENT: o `DB/infra` lê o usuário IAM do OS Service, criado por ele (sem o usuário, o `destroy` daqui falha), e a política da tabela DynamoDB está nesse usuário.
- Configure o environment `destroy` antes do primeiro uso, com *Required reviewers* e *Deployment branches* restrito a `main`.

## 5. `k8s-apply.yml`

- **Gatilho:** `workflow_dispatch`, com o input `restart-pods` (padrão `true`).
- **Quando usar:** depois que o MANAGEMENT recriar as filas e a chave do usuário IAM do OS Service ou a senha do banco deste serviço (o Deploy do MANAGEMENT só atualiza o Secret da Management), depois de ligar ou desligar o Datadog no MANAGEMENT, ou para reiniciar a API.
- **A senha do banco é do MANAGEMENT:** o Terraform de lá a gera e publica a connection string no SSM, e este K8s Apply grava a connection string nova no Secret e reinicia a API. **Se o MANAGEMENT recriar o próprio usuário IAM do OS Service**, use o Bootstrap: a política do DynamoDB precisa ser aplicada de novo no usuário novo.

---

## Secrets e Variables

Configure em **Settings → Secrets and variables → Actions**, no nível do repositório:

| Nome | Tipo | Uso |
|---|---|---|
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | Secret | Todos os jobs que acessam a AWS (o mesmo usuário IAM `terraform` do MANAGEMENT) |
| `SONAR_TOKEN` | Secret (opcional) | `_build-test.yml`: análise no SonarQube Cloud (organização `guitoniello`). Vazio, o build e os testes rodam sem a análise |
| `AWS_REGION` | Variable | Todos (`us-east-1`) |
| `ECR_REGISTRY` | Variable | `_build-push.yml` (`903936907231.dkr.ecr.us-east-1.amazonaws.com`) |
| `EKS_CLUSTER_NAME` | Variable | `_k8s-apply.yml` e `destroy.yml` (`techchallenge-oficina-eks`) |

Não há secret para o banco, o SQS, o DynamoDB nem o Datadog: a connection string do banco e a chave do usuário IAM do OS Service (filas e tabela) vêm do SSM, e o Datadog é configurado no MANAGEMENT. O secret `RDS_PASSWORD` e as variables `RDS_INSTANCE_IDENTIFIER`, `RDS_DATABASE` e `RDS_USERNAME` não são mais usados ([ADR-030](https://github.com/GuiToniello/tech-challenge-fase-4-MANAGEMENT-soat16-rm374658/blob/main/docs/adr/ADR-030-Instancia-RDS-Unica-com-Banco-por-Servico.md)) e podem ser apagados das configurações do repositório.

**Permissões IAM do usuário `terraform`:** as mesmas usadas pelo MANAGEMENT. O state fica em `techchallenge-oficina/fase-4/os-service-database.tfstate`, coberto pela permissão em `techchallenge-oficina/fase-4/*`, e o push no ECR usa a permissão em `repository/techchallenge-oficina-*`. O `DB/infra` também cria e apaga a tabela DynamoDB e a política inline do usuário do OS Service: precisa de permissões no DynamoDB, de `iam:GetUser` (o data source do usuário) e de `iam:PutUserPolicy` (com `iam:GetUserPolicy` e `iam:DeleteUserPolicy`); hoje o usuário é administrador. O apply dos manifests também lê os parâmetros do SSM (`ssm:GetParameter`): a connection string do banco e a chave do usuário IAM.

**Environment `destroy`** (Settings → Environments): crie antes do primeiro Destroy, com *Required reviewers* e *Deployment branches* restrito a `main`.

**Proteção da `main`** (Settings → Branches): exija Pull Request e os checks abaixo, que aparecem na lista depois que o primeiro PR roda.
- `build-test / build-test`
- `validate-db / terraform`
- `validate-k8s / kubectl`

Todos os callers passam os secrets com `secrets: inherit`, e todos os workflows declaram `permissions: contents: read`.

**Actions de terceiros fixadas pelo SHA:** `aws-actions/*`, `azure/setup-kubectl`, `hashicorp/setup-terraform` e `dorny/paths-filter` são referenciadas pelo SHA completo do commit, com a versão num comentário (`@<sha> # v6.3.2`), como pede a regra `githubactions:S7637` do SonarQube Cloud. Uma tag como `v6` pode ser movida para outro código, que rodaria com as credenciais da AWS. As `actions/*`, da própria GitHub, ficam pela tag. Para atualizar, troque o SHA e o comentário pelos da versão nova: `git ls-remote --tags https://github.com/<dono>/<action>` mostra o commit de cada tag (numa tag anotada, a linha terminada em `^{}`).
