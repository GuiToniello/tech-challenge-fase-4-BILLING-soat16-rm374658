# language: pt-BR
Funcionalidade: Orçamento e pagamento da ordem de serviço
  Como oficina, quero orçar a ordem de serviço validada pela Management e cobrar o cliente pelo Mercado Pago,
  para que a ordem de serviço só siga para execução depois do pagamento confirmado.

  @bdd
  Cenário: Orçamento aprovado e pago libera a ordem de serviço para execução
    Dado que a Management validou a ordem de serviço com o serviço "Troca de Vela" de 60 reais e estoque suficiente
    Quando o orçamento é gerado
    E o cliente aprova o orçamento
    Então o orçamento fica "Aguardando pagamento"
    E o cliente recebe o link de pagamento do Mercado Pago
    E os eventos publicados são: OrcamentoGerado
    Quando o pagamento é verificado no Mercado Pago
    Então o pagamento fica "Aprovado"
    E o orçamento fica "Aprovado"
    E os eventos publicados são: OrcamentoGerado, PagamentoAprovado
    E o PagamentoAprovado leva o id da cobrança e o valor de 60 reais

  @bdd
  Cenário: Cliente recusa o orçamento e a ordem de serviço não segue para execução
    Dado que a Management validou a ordem de serviço com o serviço "Troca de Vela" de 60 reais e estoque suficiente
    Quando o orçamento é gerado
    E o cliente recusa o orçamento
    Então o orçamento fica "Recusado"
    E os eventos publicados são: OrcamentoGerado, OrcamentoRecusado

  @bdd
  Cenário: Sem estoque o orçamento não é gerado e nada é publicado
    Dado que a Management validou a ordem de serviço com o serviço "Troca de Vela" de 60 reais e estoque insuficiente
    Quando o orçamento é gerado
    Então a geração do orçamento é recusada com a mensagem "Estoque insuficiente para gerar orcamento."
    E nenhum evento é publicado
