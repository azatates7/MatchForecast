package com.matchforecast.backendv2.account;

import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.springframework.data.jpa.repository.JpaRepository;

/**
 * Şifre sıfırlama token'ları.
 */
public interface PasswordResetTokenRepository extends JpaRepository<PasswordResetToken, UUID> {

    /**
     * @param tokenHash Ham token'ın SHA-256 hash'i
     * @return Token
     */
    Optional<PasswordResetToken> findByTokenHash(String tokenHash);

    /**
     * @param userId Kullanıcı id
     * @return Kullanılmamış token'lar
     */
    List<PasswordResetToken> findByUserIdAndUsedAtIsNull(int userId);
}