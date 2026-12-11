# Checklist: Mercado Pago Point em Produção

Este roteiro prepara uma ativação controlada do Point. Ele não autoriza mudança de configuração, acesso ao banco, cobrança, deploy ou publicação. Execute cada etapa somente após a aprovação operacional correspondente.

## Configuração e suspensão de novas cobranças

- [ ] Confirmar no App Service de Produção os valores efetivos, sem imprimir o conteúdo dos segredos:

  | App Setting | Estado exigido para novas cobranças |
  | --- | --- |
  | `Payments__CardOnDeliveryEnabled` | `true` para permitir novos pedidos e novas tentativas Cartão na Entrega; `false` suspende novas cobranças. |
  | `Payments__MercadoPagoPointEnabled` | `true` para disponibilizar o provider Point. |
  | `Payments__MercadoPagoPointProductionEnabled` | `true` somente em `Production`. |
  | `MercadoPagoPoint__Environment` | `Production`. |
  | `MercadoPagoPoint__AccessToken` | Referência Key Vault resolvida; nunca copiar ou registrar o token. |
  | `MercadoPagoPoint__AuthorizedDeviceIdsByEnvironment__Production__0` | ID individual do primeiro terminal autorizado. |

- [ ] Confirmar que o segredo `MercadoPagoPoint__WebhookSecret` está configurado por referência segura ao Key Vault. Ele é separado do access token; nunca registrar o valor em logs ou neste checklist.
- [ ] Durante uma suspensão, definir somente `Payments__CardOnDeliveryEnabled=false`. Manter Point Enabled, Production Enabled, Environment, token e allowlist ativos para que consultas, cancelamentos, webhooks e reconciliação de cobranças existentes continuem funcionando.
- [ ] Para retomar novas cobranças, verificar primeiro alertas, tentativas ativas e conciliação; então restaurar `Payments__CardOnDeliveryEnabled=true` com aprovação explícita.
- [ ] Manter a integração automática WMC desativada em Produção durante todas as etapas.

## Motoristas e terminais

- [ ] Cadastrar cada equipamento com seu `DeviceId` próprio em **Administração → Terminais Point**; manter o terminal ativo.
- [ ] Acrescentar os quatro dispositivos futuros em posições próprias da configuração, por exemplo `...__Production__1` até `...__Production__4`; não reutilizar o ID de outra máquina.
- [ ] Validar cada ID letra por letra com a etiqueta e a consulta do terminal no Mercado Pago. A allowlist é específica do ambiente e compara os IDs individualmente.
- [ ] Atribuir cada terminal ativo a um motorista ativo em **Vínculos de terminais**. Confirmar que cada vínculo ativo tem um único motorista e um único terminal; encerramentos preservam o histórico da associação anterior.
- [ ] Confirmar na tela do pedido que todos os vínculos Point autorizados aparecem associados ao motorista/terminal correto.

## Webhook do Mercado Pago

- [ ] No painel da aplicação Mercado Pago, no contexto de Produção da conta correta, cadastrar `https://<domínio-de-produção>/api/v1/webhooks/mercadopago` como URL HTTPS.
- [ ] Selecionar o evento **Order (Mercado Pago)**. O Point usa notificações de order, incluindo processada, cancelada, reembolsada, ação necessária, falha e expiração. Não configurar eventos de pagamento online como substitutos.
- [ ] Guardar a chave secreta gerada pelo Mercado Pago no Key Vault e referenciá-la por `MercadoPagoPoint__WebhookSecret`. Não enviar a chave em chat, ticket, comando ou log.
- [ ] Confirmar que o endpoint recebe `x-signature`, `x-request-id` e `data.id`; assinatura inválida deve receber 401. O payload recebido não deve ser tratado como estado financeiro autoritativo: o serviço consulta a order no Mercado Pago.
- [ ] Antes de qualquer cobrança real, usar o simulador de notificações do painel para validar conectividade e observar status, horário e resposta HTTP. Correlacionar por ID de notificação/order sem expor cabeçalhos ou segredos.
- [ ] Confirmar que falhas transitórias de consulta retornam resposta que permita nova entrega e que validações financeiras inválidas sejam observáveis e investigadas. Não marcar pagamento como cancelado apenas porque a solicitação de cancelamento foi aceita.
- [ ] Monitorar a aba Webhooks do Mercado Pago após a validação; conferir entrega, resposta e reenvios.

Referência oficial: [Configurar notificações de orders para Mercado Pago Point](https://www.mercadopago.com.br/developers/pt/docs/mp-point/notifications).

## Cancelamento assíncrono

- [ ] Confirmar que o modelo e a versão de software de cada terminal aceitam cancelamento via API no estado `at_terminal`, conforme a compatibilidade indicada pelo Mercado Pago.
- [ ] O provider envia `x-allow-cancelable-status: at_terminal` e a chave de idempotência exigida para o POST de cancelamento.
- [ ] Tratar a resposta da API como solicitação aceita, não como cancelamento concluído. A order pode continuar em `at_terminal` com `cancellation_requested`; aguardar webhook ou GET autoritativo confirmar `canceled` antes de marcar a cobrança cancelada.

Referências oficiais: [Cancelar order por ID](https://www.mercadopago.com.br/developers/pt/reference/in-person-payments/point/orders/cancel-order/post) e [estados de order e transação](https://www.mercadopago.com.br/developers/pt/docs/mp-point/resources/status-order-transaction).

## Schema de Produção: validação somente leitura

- [ ] Usar uma credencial de banco estritamente somente leitura, em sessão aprovada, sem migration, seed, DDL ou escrita.
- [ ] Conferir que `__EFMigrationsHistory` contém estas migrations PostgreSQL necessárias ao Point:

  - `20260917192904_AddMercadoPagoPaymentInfrastructure`
  - `20260929120000_AddCardOnDeliveryPaymentTerm`
  - `20260929201356_AddDriverPaymentTerminalArchitecture`
  - `20260930212124_AddPointPaymentAuditEvents`

- [ ] Confirmar por catálogo somente leitura as tabelas `Payments`, `PaymentTerminals`, `Drivers`, `DriverPaymentTerminalAssignments` e `PointPaymentAuditEvents`, além das colunas e índices introduzidos pelas migrations acima.
- [ ] Exemplo de consulta protegida, adaptando o nome do schema se necessário. Encerrar a transação com `ROLLBACK`:

  ```sql
  BEGIN TRANSACTION READ ONLY;

  SELECT "MigrationId", "ProductVersion"
  FROM "__EFMigrationsHistory"
  WHERE "MigrationId" IN (
      '20260917192904_AddMercadoPagoPaymentInfrastructure',
      '20260929120000_AddCardOnDeliveryPaymentTerm',
      '20260929201356_AddDriverPaymentTerminalArchitecture',
      '20260930212124_AddPointPaymentAuditEvents'
  )
  ORDER BY "MigrationId";

  ROLLBACK;
  ```

- [ ] Interromper a ativação se faltar migration, tabela, coluna, índice ou permissão somente leitura. Abrir uma solicitação separada para planejar eventual alteração de schema; este roteiro não autoriza executá-la.

## Artefato publicado

- [ ] Registrar o commit aprovado, configuração Release, identidade/versão do assembly, tamanho e SHA-256 do `Orofoods.Web.dll` produzido a partir desse commit.
- [ ] Obter uma cópia do DLL efetivamente publicado por meio de acesso remoto somente leitura aprovado. Não usar busca textual simples como prova de implementação.
- [ ] Comparar SHA-256 do DLL remoto com o DLL do pacote Release aprovado. Se houver divergência, interromper. Registrar os dois hashes e investigar a origem antes de qualquer ativação.
- [ ] Se a publicação tiver transformação legítima, documentá-la e inspecionar metadados e IL do assembly remoto com ferramenta estruturada (.NET/ILSpy), confirmando o provider Point, o header de cancelamento, as validações de Produção, a separação entre cobrança e reconciliação, webhook e bloqueios de entrega.
- [ ] Conferir que o artefato e as configurações mantêm a integração automática WMC desativada.

## Ativação controlada e monitoramento

- [ ] Confirmar aprovação explícita para deploy, alteração das flags e uma cobrança real de validação. Este checklist não concede essas autorizações.
- [ ] Manter as flags de novas cobranças fechadas até concluir schema, webhook, segredo resolvido, terminais autorizados, artefato e rollback.
- [ ] Selecionar um pedido controlado, motorista e terminal confirmados; revisar o valor esperado e obter a autorização operacional/comercial para a cobrança.
- [ ] Abrir uma única cobrança pela tela administrativa. Não repetir o comando manualmente em timeout; consultar o status e preservar a chave de idempotência da tentativa.
- [ ] Confirmar no Mercado Pago e no Orofoods o mesmo ID da order, valor e status. Aprovação só pode ocorrer com transação financeira confirmada e valor correspondente.
- [ ] Confirmar que webhook e consulta convergem para o mesmo status, que a auditoria registra ator/order/terminal/resultado sanitizado e que a entrega continua bloqueada até aprovação.
- [ ] Monitorar falhas de API, divergências de valor, assinatura de webhook, pedidos em estado ativo, solicitações de cancelamento pendentes e tentativas repetidas. Expandir para as outras quatro máquinas somente após validar a primeira.

## Rollback operacional

- [ ] Para interromper novas tentativas, definir `Payments__CardOnDeliveryEnabled=false`. Não desligar `Payments__MercadoPagoPointEnabled`, `Payments__MercadoPagoPointProductionEnabled`, token ou webhook enquanto houver tentativas ativas.
- [ ] Continuar consultando e reconciliando tentativas existentes até que cada uma alcance estado terminal confirmado. Um pedido de cancelamento em `at_terminal` permanece pendente até o Mercado Pago confirmar a order cancelada.
- [ ] Manter este código de reconciliação em execução enquanto houver pagamentos ativos. A versão anterior não separava `CardOnDeliveryEnabled` das operações existentes; reverter o binário antigo com tentativas ativas pode bloquear a reconciliação automática. Se houver falha que exija retorno de binário, manter novas cobranças suspensas e aprovar um plano de continuidade para consultar/reconciliar as orders antes de reverter.
- [ ] Após resolver tentativas e validar uma versão compatível, restaurar o artefato aprovado conforme o procedimento de release; verificar novamente hash, saúde, flags efetivas e webhook antes de reabrir cobranças.
