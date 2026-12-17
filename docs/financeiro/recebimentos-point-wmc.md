# Recebimentos Mercado Pago Point + WMC

## Escopo desta versão

A tela administrativa lista o cache de pagamentos `pos_payment`, filtra pela data do pagamento em `America/Sao_Paulo`, motorista, romaneio, situação e resultado da associação, e exporta XLSX/PDF usando os mesmos filtros. Acesso limitado a usuários com papel `Administrador`.

O cliente de sincronização usa somente `GET /v1/payments/search`, filtra `operation_type=pos_payment`, percorre páginas e divide janelas quando a API atinge o limite de offset. O cache tem chave única pelo ID do pagamento e atualiza situação, taxas líquidas informadas e estornos em novas consultas. A sincronização consulta `date_last_updated` para encontrar mudanças de estado, com janela de sobreposição de 10 minutos; a primeira execução consulta até 364 dias, limite configurável menor ou igual ao período suportado pelo Search.

O worker tem intervalo padrão de cinco minutos, é registrado em `Staging` ou `Production` somente quando `PointReceivables:SyncEnabled=true` e fica desativado por padrão. Em ambos os ambientes, token ausente ou URL diferente da API HTTPS oficial impede a inicialização quando a sincronização está habilitada. A busca usa `MercadoPagoPoint:AccessToken` vindo de secret store, mas não depende de `Payments:MercadoPagoPointEnabled`, `Payments:MercadoPagoPointProductionEnabled` nem de `Payments:CardOnDeliveryEnabled`. A busca só envia `GET` ao host HTTPS oficial `api.mercadopago.com`; redirecionamentos HTTP são desativados para esse cliente. Esta implementação não ativou sincronização nem acessou API real.

## Identificação e campos

- Os registros ficam limitados a IDs de pagamento/order, referência Orofoods esperada, tipo de operação/modalidade, terminal/POS/loja, datas, situação, valor bruto, taxas se retornadas, valor líquido, estorno e último sync. O cache e exports não guardam/exibem pagador, documento, e-mail ou dados de cartão.
- A referência `oro-order-{pedido}-attempt-{tentativa}` identifica origem Orofoods somente quando bate exatamente com o formato criado pelo fluxo atual. Um `pos_payment` sem essa referência aparece como “Point sem referência Orofoods”; isso não prova digitação manual.
- Esta primeira versão não consulta a Orders API. A tela representa somente `pos_payment` devolvido pelo Payments Search; ela não pode garantir a presença de pagamentos que a busca de pagamentos não exponha.
- A API Payments Search documenta `operation_type=pos_payment`, `date_last_updated`, paginação e valores da transação. A resposta padrão documentada não garante `terminal_id` ou taxas em todos os registros. Quando o terminal físico não vem diretamente no pagamento, a tela exibe “Origem não identificada”; não infere terminal a partir do POS sem mapeamento histórico validado.
- A API de terminais retorna identificadores do terminal e POS cadastrados atualmente, mas não comprova qual terminal foi usado por um pagamento histórico quando a transação não contém essa chave.

## Consulta WMC e associação

O leitor usa `IWmcFirebirdReader` e os relacionamentos `ROMANEIO_DST.NROROMANEIO → ROMANEIO_PED_DST.NROROMANEIO → ROMANEIO_PED_DST.NROPEDIDO → PEDIDOS.NROPEDIDO → PEDIDOS.NROVENDA → FATURAMENTOS.NROVENDA → FATURAMENTOS.CODCPAGTO → CPAGTO.CODCPAGTO`. A query é `SELECT DISTINCT`, parametriza datas, motorista e romaneio, limita `STATUS_NFE` ao literal validado `Autorizado o uso da NF-e` e exige `DATACANCELAMENTO IS NULL`. Ela não presume outros estados fiscais. Linhas exatamente duplicadas são removidas; notas diferentes do mesmo romaneio são mantidas.

O filtro de período WMC usa `ROMANEIO_DST.DATA` (`R.DATA`) conforme a consulta validada; o filtro Point usa a data/hora do pagamento. A tela identifica essa diferença.

O código do motorista WMC é exibido e filtrado separadamente do ID/nome de `Drivers`; nenhuma correspondência entre eles é inferida. `CODCPAGTO` e `CPAGTO.DESCRICAO` aparecem como dados da nota, sem filtro 61 e sem tratá-los como modalidade recebida. `AutoAssociationEnabled` e `WmcSchemaMappingValidated` permanecem `false`; portanto, nenhum pagamento é associado, baixado ou conciliado automaticamente.

A leitura fica desativada por padrão (`WmcPointReceivables:Enabled=false`), só funciona em `Staging` e também exige `WmcFirebird:Enabled=true`. A credencial e o destino devem ser os de uma réplica de homologação com conta somente leitura.

## Staging

1. Fazer deploy apenas no Staging autorizado, usando o processo de release já aprovado para esse ambiente. Esta worktree não foi publicada.
2. Aplicar a migration PostgreSQL `20261216123342_AddMercadoPagoPointReceivables` somente ao banco de Staging pelo processo aprovado para esse ambiente. O startup não aplica migrations automaticamente em Staging. Não apontar a conexão para Production.
3. Com `PointReceivables:SyncEnabled=false`, entrar com um usuário `Administrador` e conferir a navegação, datas, filtros e conteúdo vazio. Confirmar que XLSX e PDF respeitam o mesmo filtro.
4. Antes de um teste integrado somente leitura, obter autorização específica para o uso da credencial de Staging e fornecê-la via secret store na chave `MercadoPagoPoint:AccessToken`. Definir `PointReceivables:SyncEnabled=true`; manter `Payments:MercadoPagoPointEnabled=false`, `Payments:MercadoPagoPointStagingRealEnabled=false` e `Payments:CardOnDeliveryEnabled=false`. Não colocar token em arquivo, linha de comando ou log. Confirmar `MercadoPagoPoint:BaseAddress=https://api.mercadopago.com/` e que nenhum serviço usa configuração Production.
5. O worker executa uma sincronização imediatamente ao iniciar e depois a cada cinco minutos; a primeira carga consulta até 364 dias por padrão e persiste os recebimentos no PostgreSQL de Staging. Planejar a janela inicial e a carga antes de habilitá-lo. Validar IDs/status/valores por amostra anonimizada, `pos_payment` sem associação por valor, atualizações de estorno e ausência de dados de pagador/cartão em tela, arquivos e logs. Reverter `PointReceivables:SyncEnabled=false` ao fim do teste.
6. Para validar a leitura WMC, configurar somente no Staging autorizado `WmcFirebird:Enabled=true` e `WmcPointReceivables:Enabled=true`, com a conexão existente apontada para a réplica de homologação e credencial somente leitura. `SyncEnabled` Point e `AutoAssociationEnabled` permanecem `false`.
7. Conferir amostras sem dados pessoais, múltiplas NFs por romaneio, duplicidades de join, valores de `STATUS_NFE` distintos do autorizado e cancelamento por `DATACANCELAMENTO`. O filtro deliberadamente inclui apenas o literal autorizado informado e `DATACANCELAMENTO IS NULL`; não foram adicionados estados fiscais presumidos.

## Validação local

No worktree isolado, executar:

```powershell
dotnet test .\Orofoods.Web.Tests\Orofoods.Web.Tests.csproj --no-restore
dotnet build .\Orofoods.Web\Orofoods.Web.csproj --no-restore --configuration Release
```

Os testes usam bancos SQLite efêmeros ou handlers HTTP falsos. Eles não chamam Mercado Pago, não acessam Firebird e não aplicam migration a banco real.
