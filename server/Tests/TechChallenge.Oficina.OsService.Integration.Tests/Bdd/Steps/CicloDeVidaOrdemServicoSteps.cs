using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Moq;
using Reqnroll;
using TechChallenge.Oficina.OsService.Entities.Features.OrdensServico.Enums;
using TechChallenge.Oficina.OsService.Integration.Tests.Infrastructure;
using TechChallenge.Oficina.OsService.UseCases.Features.Eventos;
using TechChallenge.Oficina.OsService.UseCases.Features.Eventos.Contratos;
using TechChallenge.Oficina.OsService.UseCases.Features.OrdensServico.Commands;
using TechChallenge.Oficina.OsService.UseCases.Features.OrdensServico.ViewModels;
using Xunit;

namespace TechChallenge.Oficina.OsService.Integration.Tests.Bdd.Steps;

// Passos do CicloDeVidaOrdemServico.feature. O Reqnroll cria um IntegrationTestFixture por cenario (injecao de contexto) e o descarta no fim.
// Os eventos chegam pela EventosController com o JSON do envelope SQS, e o que iria para a fila e conferido no mock do publicador.
[Binding]
public sealed class CicloDeVidaOrdemServicoSteps
{
    // Mesmo formato dos dados do envelope SQS (camelCase) que a EventosController le; nunca montar o JSON por string, por causa da cultura pt-BR
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    private readonly IntegrationTestFixture _fixture;
    private Guid _ordemServicoId;
    private decimal _valorOrcamento;
    private ResultadoProcessamentoEvento _ultimoResultado;

    public CicloDeVidaOrdemServicoSteps(IntegrationTestFixture fixture) => _fixture = fixture;

    [Given(@"^que uma ordem de serviço foi aberta para um cliente$")]
    public async Task DadoQueUmaOrdemDeServicoFoiAberta()
    {
        var command = new CriarOrdemServicoCommand { ClienteId = Guid.NewGuid(), VeiculoId = Guid.NewGuid(), ServicoIds = [Guid.NewGuid()] };
        var criada = Assert.IsType<CreatedAtRoute<OrdemServicoViewModel>>(await _fixture.CriarOrdensServicoEndpoints().Post(command, CancellationToken.None));
        _ordemServicoId = criada.Value!.Id;
    }

    [When(@"^(?:a Execução e Produção|o Billing) publicar ""([^""]+)""$")]
    public Task QuandoOEventoForPublicado(string tipo)
    {
        object evento = tipo switch
        {
            nameof(DiagnosticoIniciado) => new DiagnosticoIniciado(_ordemServicoId),
            nameof(ExecucaoFinalizada) => new ExecucaoFinalizada(_ordemServicoId),
            nameof(PagamentoAprovado) => new PagamentoAprovado(_ordemServicoId, Guid.NewGuid(), _valorOrcamento),
            _ => throw new ArgumentOutOfRangeException(nameof(tipo), tipo, "Evento sem dados definidos neste passo.")
        };

        return ConsumirAsync(tipo, evento);
    }

    [When(@"^o Billing publicar ""OrcamentoGerado"" com valor total de ([\d.,]+)$")]
    public Task QuandoOBillingGerarOOrcamento(decimal valorTotal)
    {
        _valorOrcamento = valorTotal;
        return ConsumirAsync(nameof(OrcamentoGerado), new OrcamentoGerado(_ordemServicoId, valorTotal));
    }

    [When(@"^a Management publicar ""OrdemServicoRejeitada"" com o motivo ""([^""]*)""$")]
    public Task QuandoAManagementRejeitarAOrdem(string motivo)
        => ConsumirAsync(nameof(OrdemServicoRejeitada), new OrdemServicoRejeitada(_ordemServicoId, motivo));

    [When(@"^a ordem de serviço for entregue ao cliente$")]
    public async Task QuandoAOrdemForEntregueAoCliente()
        => Assert.IsType<Ok<OrdemServicoViewModel>>(await _fixture.CriarOrdensServicoEndpoints().AlterarParaEntregue(_ordemServicoId, CancellationToken.None));

    [Then(@"^o status da ordem de serviço deve ser ""([^""]+)""$")]
    public async Task EntaoOStatusDeveSer(string descricao)
        => Assert.Equal(descricao, (await ObterAcompanhamentoAsync()).StatusDescricao);

    [Then(@"^o valor do orçamento deve ser ([\d.,]+)$")]
    public async Task EntaoOValorDoOrcamentoDeveSer(decimal valor)
        => Assert.Equal(valor, (await ObterAcompanhamentoAsync()).ValorOrcamento);

    [Then(@"^o motivo do cancelamento deve ser ""([^""]*)""$")]
    public async Task EntaoOMotivoDoCancelamentoDeveSer(string motivo)
        => Assert.Equal(motivo, (await ObterAcompanhamentoAsync()).MotivoCancelamento);

    [Then(@"^o histórico de status deve ser:$")]
    public async Task EntaoOHistoricoDeStatusDeveSer(DataTable tabela)
        => Assert.Equal(
            tabela.Rows.Select(linha => linha["status"]),
            (await ObterAcompanhamentoAsync()).HistoricoStatus.Select(historico => historico.Status.ObterDescricao()));

    [Then(@"^a abertura da ordem de serviço deve ter sido publicada$")]
    public void EntaoAAberturaDeveTerSidoPublicada()
        => _fixture.EventosPublisherMock.Verify(p => p.PublicarAsync(
            It.Is<OrdemServicoAberta>(evento => evento.OrdemServicoId == _ordemServicoId),
            _ordemServicoId,
            It.IsAny<CancellationToken>()), Times.Once);

    [Then(@"^devem ter sido publicadas as mudanças de status:$")]
    public void EntaoDevemTerSidoPublicadasAsMudancasDeStatus(DataTable tabela)
    {
        _fixture.EventosPublisherMock.Verify(p => p.PublicarAsync(
            It.IsAny<OrdemServicoStatusAlterado>(), _ordemServicoId, It.IsAny<CancellationToken>()), Times.Exactly(tabela.RowCount));

        foreach (var linha in tabela.Rows)
        {
            var de = (int)StatusPelaDescricao(linha["de"]);
            var para = (int)StatusPelaDescricao(linha["para"]);
            _fixture.EventosPublisherMock.Verify(p => p.PublicarAsync(
                It.Is<OrdemServicoStatusAlterado>(evento => evento.StatusAnterior == de && evento.StatusNovo == para),
                _ordemServicoId,
                It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Then(@"^o histórico da saga deve ser:$")]
    public async Task EntaoOHistoricoDaSagaDeveSer(DataTable tabela)
    {
        var historico = Assert.IsType<Ok<IReadOnlyCollection<EventoHistoricoSagaViewModel>>>(
            await _fixture.CriarOrdensServicoEndpoints().GetHistoricoSaga(_ordemServicoId, CancellationToken.None)).Value!;

        Assert.Equal(
            tabela.Rows.Select(linha => (linha["tipo"], linha["origem"], linha["resultado"])),
            historico.Select(evento => (evento.Tipo, evento.Origem, evento.Resultado)));
    }

    [Then(@"^o último evento deve ser ""(Processado|Ignorado)""$")]
    public void EntaoOUltimoEventoDeveSer(ResultadoProcessamentoEvento resultado)
        => Assert.Equal(resultado, _ultimoResultado);

    private async Task ConsumirAsync(string tipo, object evento)
        => _ultimoResultado = await _fixture.CriarEventosController().ProcessarAsync(
            tipo, JsonSerializer.Serialize(evento, evento.GetType(), OpcoesJson), CancellationToken.None);

    private async Task<AcompanhamentoOrdemServicoViewModel> ObterAcompanhamentoAsync()
        => Assert.IsType<Ok<AcompanhamentoOrdemServicoViewModel>>(
            await _fixture.CriarOrdensServicoEndpoints().GetAcompanhamento(_ordemServicoId, CancellationToken.None)).Value!;

    private static StatusOrdemServico StatusPelaDescricao(string descricao)
        => Enum.GetValues<StatusOrdemServico>().Single(status => status.ObterDescricao() == descricao);
}
