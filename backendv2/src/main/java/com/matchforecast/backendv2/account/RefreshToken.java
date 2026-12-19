package com.matchforecast.backendv2.account;

import java.time.Instant;
import java.util.UUID;

import jakarta.persistence.Column;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.Table;
import org.hibernate.annotations.DynamicUpdate;

/**
 * V1'in refresh_tokens tablosu. Ham token hiçbir yerde saklanmaz, yalnızca SHA-256 hash'i (küçük harf hex).
 * V1 ve v2 aynı tabloyu kullandığı için v1'de alınan refresh token v2'de, v2'de alınan v1'de yenilenebilir.
 */
@Entity
@DynamicUpdate
@Table(schema = "matchforecast", name = "refresh_tokens")
public class RefreshToken {

    @Id
    private UUID id;

    @Column(name = "user_id", updatable = false)
    private int userId;

    @Column(name = "token_hash", updatable = false)
    private String tokenHash;

    @Column(name = "expires_at", updatable = false)
    private Instant expiresAt;

    @Column(name = "revoked_at")
    private Instant revokedAt;

    @Column(name = "replaced_by_token_hash")
    private String replacedByTokenHash;

    // BaseEntity kolonları: v1'deki varsayılanlarla aynı değerler yazılır.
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
    protected RefreshToken() {
    }

    /**
     * Yeni refresh token kaydı.
     *
     * @param userId Kullanıcı id
     * @param tokenHash Ham token'ın SHA-256 hash'i
     * @param expiresAt Son geçerlilik anı
     * @param now Oluşturma anı
     */
    public RefreshToken(int userId, String tokenHash, Instant expiresAt, Instant now) {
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

    public Instant getRevokedAt() {
        return revokedAt;
    }

    public void setRevokedAt(Instant revokedAt) {
        this.revokedAt = revokedAt;
    }

    public void setReplacedByTokenHash(String replacedByTokenHash) {
        this.replacedByTokenHash = replacedByTokenHash;
    }
}