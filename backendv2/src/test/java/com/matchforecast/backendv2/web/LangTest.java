package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;

import com.matchforecast.backendv2.models.response.account.PasswordResponse;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.web.context.request.RequestContextHolder;
import org.springframework.web.context.request.ServletRequestAttributes;

/**
 * İstek dili ve şifre önerisi (v1'deki LocalizationTests ile aynı örnekler).
 */
class LangTest {

    private final PasswordController passwords = new PasswordController();

    @AfterEach
    void clearRequest() {
        RequestContextHolder.resetRequestAttributes();
    }

    private static void language(String header) {
        MockHttpServletRequest request = new MockHttpServletRequest();
        if (header != null) {
            request.addHeader("Accept-Language", header);
        }

        RequestContextHolder.setRequestAttributes(new ServletRequestAttributes(request));
    }

    @ParameterizedTest
    @CsvSource(nullValues = "null", delimiter = '|', value = {"null|Şifre uzunluğu", "tr-TR|Şifre uzunluğu", "en-US|Password length",
        "de-DE|Die Passwortlänge", "fr-FR|Şifre uzunluğu", "fr, de;q=0.8, en;q=0.5|Die Passwortlänge"})
    void invalidLengthMessageFollowsTheRequestLanguage(String header, String expected) {
        language(header);

        ResponseEntity<?> response = passwords.generate(5);

        assertThat(response.getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(((ProblemDetail) response.getBody()).getDetail()).startsWith(expected);
    }

    @Test
    void textWithoutGermanFallsBackToEnglish() {
        language("de");

        assertThat(Lang.t("Maç bulunamadı.", "Match not found.")).isEqualTo("Match not found.");
    }

    @Test
    void outsideARequestTextIsTurkish() {
        assertThat(Lang.t("tr", "en", "de")).isEqualTo("tr");
    }

    @Test
    void suggestedPasswordHasEveryCharacterGroupAndIsNotCached() {
        for (int i = 0; i < 200; i++) {
            ResponseEntity<?> response = passwords.generate(8);

            assertThat(((PasswordResponse) response.getBody()).password()).hasSize(8).matches(".*[A-Z].*").matches(".*[a-z].*").matches(".*[2-9].*")
                .matches(".*[!@#$%^&*\\-_=+?].*").doesNotContainPattern("[0O1lI]");
            assertThat(response.getHeaders().getCacheControl()).isEqualTo("no-store");
        }
    }
}
