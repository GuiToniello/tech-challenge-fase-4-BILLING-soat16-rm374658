locals {
  common_tags = {
    Project     = var.project_name
    Environment = var.environment
    ManagedBy   = "terraform"
  }

  # Prefixo dos recursos deste repo (hoje so a tabela DynamoDB), para nao colidir com os do DB/infra
  # dos outros repos. O banco PostgreSQL fica na instancia RDS unica da MANAGEMENT (ADR-030).
  name_prefix = "${var.project_name}-billing"
}
