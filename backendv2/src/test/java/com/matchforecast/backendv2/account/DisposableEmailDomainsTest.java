package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

/**
 * Geçici e-posta servisleri; v1'deki kurallar (alt alan adları dahil, büyük / küçük harf fark etmez).
 */
class DisposableEmailDomainsTest {

    @Test
    void knownServicesAndSubdomainsAreRejected() {
        assertThat(DisposableEmailDomains.isDisposable("a@mailinator.com")).isTrue();
        assertThat(DisposableEmailDomains.isDisposable("a@x.y.Mailinator.COM")).isTrue();
        assertThat(DisposableEmailDomains.isDisposable("a@yopmail.fr.")).isTrue();
    }

    @Test
    void permanentAddressesAreAllowed() {
        assertThat(DisposableEmailDomains.isDisposable("azat@gmail.com")).isFalse();
        assertThat(DisposableEmailDomains.isDisposable("a@notmailinator.com")).isFalse();
        assertThat(DisposableEmailDomains.isDisposable("no-at-sign")).isFalse();
    }
}