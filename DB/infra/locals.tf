locals {
  common_tags = {
    Project     = var.project_name
    Environment = var.environment
    ManagedBy   = "terraform"
  }

  # Prefixo dos recursos deste repo (hoje so a tabela DynamoDB), para nao colidir com os do DB/infra
  # do repo MANAGEMENT. O usuario IAM (iam.tf) e da MANAGEMENT e e lido pelo nome, com var.project_name.
  name_prefix = "${var.project_name}-os"
}
