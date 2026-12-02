using Microsoft.AspNetCore.Http.HttpResults;
using Moq;
using Reqnroll;
using TechChallenge.Oficina.Billing.Integration.Tests.Infrastructure;
using TechChallenge.Oficina.Billing.Pagamentos.Features.Gateways;
using TechChallenge.Oficina.Billing.UseCases.Features.Eventos;
using TechChallenge.Oficina.Billing.UseCases.Features.Eventos.Contratos;
using TechChallenge.Oficina.Billing.UseCases.Features.Orcamentos.ViewModels;
using TechChallenge.Oficina.Billing.UseCases.Features.Pagamentos.ViewModels;
using Xunit;

namespace TechChallenge.Oficina.Billing.Integration.Tests.Bdd.Steps;

// Passos do OrcamentoPagamento.feature. O Reqnroll cria um IntegrationTestFixture por cenario (injecao de contexto) e o descarta no fim.
// A OrdemServicoValidada chega pela EventosController (JSON do envelope SQS), o Mercado Pago e o gateway simulado (sempre aprova)
// e o que iria para a fila e conferido no mock do publicador.
[Binding]
public sealed class OrcamentoPagamentoSteps
{
    private readonly IntegrationTestFixture _fixture;
    private readonly Guid _ordemServicoId = Guid.NewGuid();
    private object? _respostaGeracao;
    private PagamentoViewModel? _cobranca;

    public OrcamentoPagamentoSteps(IntegrationTestFixture fixture) => _fixture = fixture;

    [Given(@"^que a Management validou a ordem de serviço com o serviço ""([^""]*)"" de (\d+) reais e estoque (suficiente|insuficiente)$")]
    public async Task DadoQueAManagementValidouAOrdem(string servico, decimal valor, string estoque)
    {
        var evento = new OrdemServicoValidada(
            _ordemServicoId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            CenarioOrdemServico.EmailCliente,
            estoque == "suficiente",
            [new ServicoValidado(Guid.NewGuid(), servico, valor)],
            valor);

        Assert.Equal(ResultadoProcessamentoEvento.Processado, await CenarioOrdemServico.ProcessarAsync(_fixture, evento));
    }

    [When(@"^o orçamento é gerado$")]
    public async Task QuandoOOrcamentoEGerado()
        => _respostaGeracao = await _fixture.CriarOrcamentosEndpoints().Gerar(_ordemServicoId, CancellationToken.None);

    [When(@"^o cliente aprova o orçamento$")]
    public async Task QuandoOClienteAprovaOOrcamento()
        => _cobranca = Assert.IsType<Ok<AprovacaoOrcamentoViewModel>>(
            await _fixture.CriarOrcamentosEndpoints().Aprovar(_ordemServicoId, CancellationToken.None)).Value!.Pagamento;

    [When(@"^o cliente recusa o orçamento$")]
    public async Task QuandoOClienteRecusaOOrcamento()
        => Assert.IsType<Ok<OrcamentoViewModel>>(await _fixture.CriarOrcamentosEndpoints().Recusar(_ordemServicoId, CancellationToken.None));

    [When(@"^o pagamento é verificado no Mercado Pago$")]
    public async Task QuandoOPagamentoEVerificado()
        => Assert.IsType<Ok<PagamentoViewModel>>(await _fixture.CriarPagamentosEndpoints().Verificar(_ordemServicoId, CancellationToken.None));

    [Then(@"^o orçamento fica ""([^""]*)""$")]
    public async Task EntaoOOrcamentoFica(string status)
        => Assert.Equal(status, Assert.IsType<Ok<OrcamentoViewModel>>(
            await _fixture.CriarOrcamentosEndpoints().GetById(_ordemServicoId, CancellationToken.None)).Value!.StatusDescricao);

    [Then(@"^o pagamento fica ""([^""]*)""$")]
    public async Task EntaoOPagamentoFica(string status)
        => Assert.Equal(status, Assert.IsType<Ok<PagamentoViewModel>>(
            await _fixture.CriarPagamentosEndpoints().GetById(_ordemServicoId, CancellationToken.None)).Value!.StatusDescricao);

    // O checkout do gateway simulado: a URL fixa seguida do id da OS
    [Then(@"^o cliente recebe o link de pagamento do Mercado Pago$")]
    public void EntaoOClienteRecebeOLinkDePagamento()
        => Assert.Equal($"{GatewayPagamentoSimulado.UrlCheckout}{_ordemServicoId}", Assert.IsType<PagamentoViewModel>(_cobranca).LinkPagamento);

    [Then(@"^os eventos publicados são: (.+)$")]
    public void EntaoOsEventosPublicadosSao(string eventos)
        => Assert.Equal(eventos.Split(", "), EventosPublicados());

    [Then(@"^nenhum evento é publicado$")]
    public void EntaoNenhumEventoEPublicado()
        => Assert.Empty(EventosPublicados());

    [Then(@"^o PagamentoAprovado leva o id da cobrança e o valor de (\d+) reais$")]
    public void EntaoOPagamentoAprovadoLevaACobrancaEOValor(decimal valor)
    {
        var cobrancaId = Assert.IsType<PagamentoViewModel>(_cobranca).Id;
        _fixture.EventosPublisherMock.Verify(p => p.PublicarAsync(
            new PagamentoAprovado(_ordemServicoId, cobrancaId, valor),
            _ordemServicoId,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Then(@"^a geração do orçamento é recusada com a mensagem ""([^""]*)""$")]
    public void EntaoAGeracaoDoOrcamentoERecusada(string mensagem)
        => Assert.Equal(mensagem, Assert.IsType<BadRequest<Dictionary<string, string?>>>(_respostaGeracao).Value!["message"]);

    // Tipos dos eventos desta OS que foram para o publicador, na ordem em que foram publicados
    private IEnumerable<string> EventosPublicados()
        => _fixture.EventosPublisherMock.Invocations
            .Where(invocacao => invocacao.Method.Name == "PublicarAsync" && Equals(invocacao.Arguments[1], _ordemServicoId))
            .Select(invocacao => invocacao.Arguments[0].GetType().Name);
}
