# Deployment runbook (Phase 8.6)

Decision and evidence: D-43 in `DECISIONS.md`; measurements: RESULTS section 4. Git Bash syntax. **Never paste the DB connection string anywhere** (chat, files, logs); it lives only in the Container App secret `dbconn`.

## Architecture

```
browser -> Azure Container Apps ingress (HTTPS, scale-to-zero, Southeast Asia)
             one app, one replica, 1.0 vCPU / 2 GiB total, containers share localhost:
               api     ghcr.io/<owner>/<repo>:sha-<short>   0.25 vCPU / 0.5 GiB  (built and pushed by CI)
               ollama  <acr>.azurecr.io/cinefind-ollama:v0.40.12-gemma  0.75 vCPU / 1.5 GiB  (CPU only, embeddinggemma baked in)
           api -> http://localhost:11434 (embed query) and -> Neon Free (Postgres 17 + pgvector, Singapore) over TLS
```

- The Ollama image carries the Gemma model, so it stays in a **private** registry (Gemma terms attach conditions to redistribution). The API image has no secrets and no Wikipedia text; its GHCR package is public so no pull credentials are needed.
- Ollama image: `deploy/ollama/Dockerfile` (multi-stage, GPU backends deleted, flattened; 646 MB compressed vs 3.88 GB). Version pinned to the one used for the eval.
- Container Apps requires `linux/amd64` images and a valid total CPU/memory pair (1.0 / 2.0 here).

## One-time setup

```bash
export MSYS_NO_PATHCONV=1          # stops Git Bash rewriting Azure resource IDs
az login
for p in Microsoft.ContainerRegistry Microsoft.App Microsoft.OperationalInsights Microsoft.ManagedIdentity; do az provider register -n $p --wait; done
az extension add --name containerapp --upgrade -y
az group create -n cinefind-rg -l southeastasia

# Private registry + Ollama image
ACR=cinefind$RANDOM$RANDOM; echo $ACR          # keep this value
az acr create -g cinefind-rg -n $ACR --sku Standard
az acr login -n $ACR
docker build -t $ACR.azurecr.io/cinefind-ollama:v0.40.12-gemma deploy/ollama
docker push $ACR.azurecr.io/cinefind-ollama:v0.40.12-gemma
```

**Database (Neon):** create a project on Postgres 17 (Singapore) and copy the *direct (unpooled)* connection string into `NEON_URL` in your terminal. The dump skips the `bk_*` bake-off tables and the data of `FilmArticles` (schema is kept). It contains Wikipedia text: never commit it (`cinefind.dump` is in `.gitignore`).

```bash
export NEON_URL='<direct connection string>'
docker exec cinefind-db-1 pg_dump -U cinefind -d cinefind -Fc --no-owner --no-privileges --exclude-table='bk_*' --exclude-table-data='"FilmArticles"' > cinefind.dump
docker exec -i cinefind-db-1 pg_restore -v --no-owner --no-privileges -d "$NEON_URL" < cinefind.dump
docker exec -it cinefind-db-1 psql "$NEON_URL" -c 'SELECT (SELECT count(*) FROM "Films") AS films, (SELECT count(*) FROM "FilmChunks") AS chunks, (SELECT count(*) FROM "Films" WHERE "Embedding" IS NOT NULL) AS embedded;'
```

**Environment, identity, app:**

```bash
az containerapp env create -n cinefind-env -g cinefind-rg -l southeastasia
az identity create -g cinefind-rg -n cinefind-id -l southeastasia
ID=$(az identity show -g cinefind-rg -n cinefind-id --query id -o tsv)
PID=$(az identity show -g cinefind-rg -n cinefind-id --query principalId -o tsv)
sleep 60                                         # a new identity needs time to replicate before the role assignment
az role assignment create --assignee-object-id $PID --assignee-principal-type ServicePrincipal --role AcrPull --scope $(az acr show -n $ACR --query id -o tsv)
ENVID=$(az containerapp env show -n cinefind-env -g cinefind-rg --query id -o tsv)

REPO=$(git remote get-url origin | sed -E 's#.*github.com[:/]##; s#\.git$##' | tr 'A-Z' 'a-z')
git fetch origin && SHA=$(git rev-parse --short=7 origin/main)
docker manifest inspect ghcr.io/$REPO:sha-$SHA >/dev/null && echo image-ok

cat > app.generated.yaml <<EOF
location: southeastasia
identity:
  type: UserAssigned
  userAssignedIdentities:
    $ID: {}
properties:
  environmentId: $ENVID
  configuration:
    ingress:
      external: true
      targetPort: 8080
      allowInsecure: false
    registries:
      - server: $ACR.azurecr.io
        identity: $ID
  template:
    containers:
      - name: api
        image: ghcr.io/$REPO:sha-$SHA
        resources: { cpu: 0.25, memory: 0.5Gi }
        env:
          - { name: Ai__OllamaUrl, value: "http://localhost:11434" }
          - { name: HttpsRedirection, value: "false" }
          - { name: ASPNETCORE_FORWARDEDHEADERS_ENABLED, value: "true" }
      - name: ollama
        image: $ACR.azurecr.io/cinefind-ollama:v0.40.12-gemma
        resources: { cpu: 0.75, memory: 1.5Gi }
    scale: { minReplicas: 0, maxReplicas: 1 }
EOF
az containerapp create -n cinefind -g cinefind-rg --yaml app.generated.yaml
```

`allowInsecure: false` is required: without it `create` fails with a 400 ("JSON value could not be converted to System.Boolean"). `app.generated.yaml` holds subscription paths and is gitignored.

**Secret:** the connection string must be Npgsql `key=value` format, not a `postgresql://` URI, without `channel_binding`: `Host=<host>;Database=<db>;Username=<role>;Password=<pw>;SSL Mode=Require` (wrap the password in double quotes if it contains `;`). A malformed string makes `/api/search` return a plain 500 (`ArgumentException` in the log), not 503.

```bash
read -rsp 'DB connection string: ' DBCONN; echo
az containerapp secret set -n cinefind -g cinefind-rg --secrets dbconn="$DBCONN"
az containerapp update -n cinefind -g cinefind-rg --container-name api --set-env-vars "ConnectionStrings__Default=secretref:dbconn" --revision-suffix v$RANDOM
az containerapp show -n cinefind -g cinefind-rg --query properties.configuration.ingress.fqdn -o tsv
```

A secret change only applies to a **new revision**, hence `--revision-suffix` on every secret rotation.

## Routine operations

```bash
# Manual deploy or rollback (normal deploys are automatic, see below)
az containerapp update -n cinefind -g cinefind-rg --container-name api --image ghcr.io/$REPO:sha-<short>

# Logs (errors only; search text is never logged)
az containerapp logs show -n cinefind -g cinefind-rg --container api --type console --tail 150 --format text | grep -iE 'exception|error|fail' | cut -c1-300 | tail -15
az containerapp logs show -n cinefind -g cinefind-rg --container ollama --type console --tail 50 --format text
```

- **Data refresh** (after a re-ingest or re-embed on the desktop): dump as above and restore into an empty Neon database, then update the secret. Re-embedding changes vectors, so run the full eval first (agent.md section 5).
- **Schema changes:** apply EF migrations to Neon from the desktop (`dotnet ef database update -p CineFind.Core -s CineFind.Api --connection "<direct string>"`; not yet exercised) before deploying code that needs them.
- **Stop everything:** `az group delete -n cinefind-rg` (removes the app, registry and identity; the Neon project is separate).

## Continuous deployment
Every push to `main` that passes `test` and `docker` runs the `deploy` job in `ci.yml`: `azure/login@v3` (OIDC, no stored credentials) as `cinefind-deployer`, then `az containerapp update --container-name api --image ghcr.io/<owner>/<repo>:sha-<7>`, then a fixed-phrase `/api/search` smoke test that must return 200 (up to 12 tries, because the replica scales up from zero). Only the api image is deployed automatically. The Ollama image, secrets, scale settings, data and schema migrations stay manual.

One-time setup:
```bash
export MSYS_NO_PATHCONV=1
az identity create -g cinefind-rg -n cinefind-deployer -l southeastasia
DPID=$(az identity show -g cinefind-rg -n cinefind-deployer --query principalId -o tsv)
az identity federated-credential create -g cinefind-rg --identity-name cinefind-deployer --name github-production --issuer https://token.actions.githubusercontent.com --subject 'repo:<owner>@<ownerId>/<repo>@<repoId>:environment:production' --audiences api://AzureADTokenExchange
sleep 60
az role assignment create --assignee-object-id $DPID --assignee-principal-type ServicePrincipal --role Contributor --scope $(az group show -n cinefind-rg --query id -o tsv)
```
GitHub repository secrets: `AZURE_CLIENT_ID` (the identity's client id), `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`. The `production` environment is created on the first run.

The federated-credential **subject must use the numeric-ID form** shown above. The classic `repo:owner/repo:...` form fails with AADSTS700213. The error message prints the exact subject GitHub sent, so copy it from there.

## Costs and limits (verified Dec 2026 unless marked)

- Container Apps free grant per subscription per month: 180,000 vCPU-s, 360,000 GiB-s, 2M requests. At 1 vCPU / 2 GiB that is about 50 active hours. A replica is active while starting or serving and for a cool-down after the last request (default believed to be about 5 min; unverified).
- Neon Free: 1 GB storage per project, 100 CU-hours/month, scale-to-zero after 5 min of idle.
- Azure free account: the $200 credit lasts 30 days. After that the subscription is disabled unless upgraded to pay-as-you-go; free amounts continue to apply after upgrading. One free account per customer, not per card. ACR Standard is free for 12 months on a free account (confirm in the portal; unverified).
- Cold start (first request after idle) = replica start + image pull + model load (about 2 s). Not yet measured end to end.
- Unverified: per-IP rate limiting behind the Azure ingress (needs forwarded headers; `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` is set). Test with two clients.

## Rejected for hosting (see D-43)

Hugging Face Docker Spaces (needs a paid plan), free Azure VMs (1 GiB RAM), an all-in-one VM on the $200 credit (lasts 30 days), hosted embedding APIs (model change means re-embed and re-eval), Qwen embedding (different dimension and worse in the bake-off), `qwen3:8b` (v2 only).

- **Schema changes:** generate an idempotent script and apply it with psql, so the connection string never leaves the shell: `dotnet ef migrations script --idempotent -p CineFind.Core -s CineFind.Api -o neon-migrate.sql`, review it, then `docker exec -i cinefind-db-1 psql "$NEON_URL" -v ON_ERROR_STOP=1 < neon-migrate.sql` (used for AddFranchise, D-48). `dotnet ef database update --connection` is still untested. **Order matters:** migrate Neon first, push to `main` second; the CD smoke test only covers `/api/search`.
- **New columns' data:** copy it from the local DB with `\copy` into a temp table and one `UPDATE` (D-48) instead of a full dump/restore or a TMDB re-run.