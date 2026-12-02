output "dynamodb_historico_pagamentos_nome" {
  value = aws_dynamodb_table.historico_pagamentos.name
}

output "dynamodb_historico_pagamentos_arn" {
  value = aws_dynamodb_table.historico_pagamentos.arn
}
