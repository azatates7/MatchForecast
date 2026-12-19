package com.matchforecast.backendv2.account;

import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.springframework.data.jpa.repository.JpaRepository;

/**
 * Refresh_tokens tablosu erişimi.
 */
public interface RefreshTokenRepository extends JpaRepository<RefreshToken, UUID> {

    /**
     * Hash'e göre token kaydı.
     *
     * @param tokenHash Ham token'ın SHA-256 hash'i
     * @return Kayıt
     */
    Optional<RefreshToken> findByTokenHash(String tokenHash);

    /**
     * Kullanıcının iptal edilmemiş tüm token'ları.
     *
     * @param userId Kullanıcı id
     * @return Aktif kayıtlar
     */
    List<RefreshToken> findByUserIdAndRevokedAtIsNull(int userId);
}