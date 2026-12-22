package com.matchforecast.backendv2.models.request.account;

/**
 * V1'deki PhoneRequest.
 *
 * @param phone Numara (ülke kodlu ya da Türkiye yurt içi biçim)
 */
public record PhoneRequest(String phone) {
}
