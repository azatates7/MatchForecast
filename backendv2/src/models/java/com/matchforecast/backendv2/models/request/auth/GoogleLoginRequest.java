package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki GoogleLoginRequest.
 *
 * @param idToken Google Identity Services butonunun verdiği ID token
 */
public record GoogleLoginRequest(String idToken) {
}
