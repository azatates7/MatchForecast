package com.matchforecast.backendv2.web;

import com.matchforecast.backendv2.account.PasswordGenerator;
import org.springframework.http.CacheControl;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Şifre önerisi; v1'deki PasswordController ile aynı sözleşme.
 * Kayıt ekranında (henüz token yokken) kullanıldığı için anonimdir. Hiçbir veriye erişmez, hiçbir şey saklamaz.
 */
@RestController
@RequestMapping("/api/v2/password")
public class PasswordController {

    /**
     * @param password Üretilen şifre
     * @param length Uzunluğu
     */
    public record PasswordResponse(String password, int length) {
    }

    /**
     * Rastgele, güvenli bir şifre üretir (büyük/küçük harf, rakam ve sembol içerir).
     *
     * @param length Şifre uzunluğu (8-128, varsayılan 16)
     * @return Şifre ve uzunluğu; uzunluk sınır dışındaysa 400
     */
    @GetMapping
    public ResponseEntity<?> generate(@RequestParam(defaultValue = "16") int length) {
        if (length < PasswordGenerator.MIN_LENGTH || length > PasswordGenerator.MAX_LENGTH) {
            return ResponseEntity.badRequest().body(ProblemDetail.forStatusAndDetail(HttpStatus.BAD_REQUEST, Lang.t(
                "Şifre uzunluğu " + PasswordGenerator.MIN_LENGTH + " ile " + PasswordGenerator.MAX_LENGTH + " arasında olmalı.",
                "Password length must be between " + PasswordGenerator.MIN_LENGTH + " and " + PasswordGenerator.MAX_LENGTH + ".",
                "Die Passwortlänge muss zwischen " + PasswordGenerator.MIN_LENGTH + " und " + PasswordGenerator.MAX_LENGTH + " liegen.")));
        }

        // Şifre tarayıcı ya da proxy önbelleğine düşmesin.
        return ResponseEntity.ok().cacheControl(CacheControl.noStore()).body(new PasswordResponse(PasswordGenerator.generate(length), length));
    }
}
