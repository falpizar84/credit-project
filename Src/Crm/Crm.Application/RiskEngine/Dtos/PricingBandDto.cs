namespace Crm.Application.RiskEngine.Dtos;

public record PricingBandDto(decimal MinScore, decimal MaxScore, decimal InterestRate, decimal MaxAmount);
