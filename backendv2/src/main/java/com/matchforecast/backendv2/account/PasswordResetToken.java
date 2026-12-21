package com.matchforecast.backendv2.account;

import java.time.Instant;
import java.util.UUID;

import jakarta.persistence.Column;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.Table;

/**
 * V1'in password_reset_tokens tablosu: "Şifremi unuttum" bağlantısındaki tek kullanımlık token. Ham token saklanmaz, yalnızca SHA-256 hash'i.
 */
@Entity
@Table(schema = "matchforecast", name = "password_reset_tokens")
public class PasswordResetToken {

    @Id
    private UUID id;

    @Column(name = "user_id", updatable = false)
    private int userId;

    @Column(name = "token_hash", updatable = false)
    private String tokenHash;

    @Column(name = "expires_at", updatable = false)
    private Instant expiresAt;

    @Column(name = "used_at")
    private Instant usedAt;

    @Column(name = "created_at", updatable = false)
    private Instant createdAt;

    @Column(name = "created_by", updatable = false)
    private String createdBy;

    @Column(updatable = false)
    private int status;

    @Column(name = "is_deleted", updatable = false)
    private boolean deleted;

    /**
     * JPA için.
     */
    protected PasswordResetToken() {
    }

    /**
     * Yeni sıfırlama token'ı.
     *
     * @param userId Kullanıcı id
     * @param tokenHash Ham token'ın SHA-256 hash'i
     * @param expiresAt Son geçerlilik anı
     * @param now Oluşturma anı
     */
    public PasswordResetToken(int userId, String tokenHash, Instant expiresAt, Instant now) {
        this.id = UUID.randomUUID();
        this.userId = userId;
        this.tokenHash = tokenHash;
        this.expiresAt = expiresAt;
        this.createdAt = now;
        this.createdBy = "System";
    }

    public int getUserId() {
        return userId;
    }

    public String getTokenHash() {
        return tokenHash;
    }

    public Instant getExpiresAt() {
        return expiresAt;
    }

    public Instant getUsedAt() {
        return usedAt;
    }

    public void setUsedAt(Instant usedAt) {
        this.usedAt = usedAt;
    }
}