# language: pt-BR
Funcionalidade: Ciclo de vida da ordem de serviço
  Como oficina
  Quero que a ordem de serviço avance pelos eventos da saga até a entrega
  Para que o cliente acompanhe o status e os outros serviços sejam avisados de cada mudança

  Contexto:
    Dado que uma ordem de serviço foi aberta para um cliente

  @bdd
  Cenário: Ordem de serviço percorre o ciclo completo até a entrega
    Quando a Execução e Produção publicar "DiagnosticoIniciado"
    E o Billing publicar "OrcamentoGerado" com valor total de 389,90
    E o Billing publicar "PagamentoAprovado"
    E a Execução e Produção publicar "ExecucaoFinalizada"
    E a ordem de serviço for entregue ao cliente
    Então o status da ordem de serviço deve ser "Entregue"
    E o valor do orçamento deve ser 389,90
    E o histórico de status deve ser:
      | status               |
      | Recebida             |
      | Em diagnóstico       |
      | Aguardando aprovação |
      | Em execução          |
      | Finalizada           |
      | Entregue             |
    E a abertura da ordem de serviço deve ter sido publicada
    E devem ter sido publicadas as mudanças de status:
      | de                   | para                 |
      | Recebida             | Em diagnóstico       |
      | Em diagnóstico       | Aguardando aprovação |
      | Aguardando aprovação | Em execução          |
      | Em execução          | Finalizada           |
      | Finalizada           | Entregue             |
    E o histórico da saga deve ser:
      | tipo                | origem    | resultado  |
      | DiagnosticoIniciado | execution | Processado |
      | OrcamentoGerado     | billing   | Processado |
      | PagamentoAprovado   | billing   | Processado |
      | ExecucaoFinalizada  | execution | Processado |

  @bdd
  Cenário: Ordem de serviço rejeitada pela Management é cancelada (compensação)
    Quando a Management publicar "OrdemServicoRejeitada" com o motivo "Cliente nao encontrado."
    Então o status da ordem de serviço deve ser "Cancelada"
    E o motivo do cancelamento deve ser "Cliente nao encontrado."
    E devem ter sido publicadas as mudanças de status:
      | de       | para      |
      | Recebida | Cancelada |
    E o histórico da saga deve ser:
      | tipo                  | origem     | resultado  |
      | OrdemServicoRejeitada | management | Processado |

  @bdd
  Cenário: Evento entregue de novo pela fila é ignorado sem nova publicação
    Quando a Execução e Produção publicar "DiagnosticoIniciado"
    E a Execução e Produção publicar "DiagnosticoIniciado"
    Então o último evento deve ser "Ignorado"
    E o status da ordem de serviço deve ser "Em diagnóstico"
    E devem ter sido publicadas as mudanças de status:
      | de       | para           |
      | Recebida | Em diagnóstico |
    E o histórico da saga deve ser:
      | tipo                | origem    | resultado  |
      | DiagnosticoIniciado | execution | Processado |
      | DiagnosticoIniciado | execution | Ignorado   |
