package com.matchforecast.backendv2.models.request.account;

/**
 * V1'deki PhoneCodeRequest.
 *
 * @param code SMS ile gelen 6 haneli kod
 */
public record PhoneCodeRequest(String code) {
}
