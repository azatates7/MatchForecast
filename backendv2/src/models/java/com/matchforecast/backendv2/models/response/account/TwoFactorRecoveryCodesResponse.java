package com.matchforecast.backendv2.models.response.account;

import java.util.List;

/**
 * @param recoveryCodes Kurtarma kodları (düz halleri yalnızca bu yanıtta görülür)
 */
public record TwoFactorRecoveryCodesResponse(List<String> recoveryCodes) {
}
