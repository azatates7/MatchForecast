package com.matchforecast.backendv2.account;

import java.time.Instant;

import jakarta.persistence.Column;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.Table;
import org.hibernate.annotations.DynamicUpdate;

/**
 * V1'in users tablosu (şema: matchforecast).
 * Tablonun sahibi v1'in EF Core migration'larıdır; burada yalnızca v2'nin ihtiyaç duyduğu kolonlar eşlenir.
 * V2 yalnızca giriş sırasında değişen kolonları yazar (kilitleme sayacı, son giriş, yeniden hash'lenen şifre).
 * @DynamicUpdate: UPDATE yalnızca değişen kolonları içerir; v1'in aynı anda yazdığı diğer kolonların üzerine yazılmaz.
 */
@Entity
@DynamicUpdate
@Table(schema = "matchforecast", name = "users")
public class UserAccount {

    @Id
    private Integer id;

    @Column(name = "user_name", updatable = false)
    private String userName;

    @Column(updatable = false)
    private String email;

    @Column(name = "display_name", updatable = false)
    private String displayName;

    @Column(name = "password_hash")
    private String passwordHash;

    @Column(name = "is_active", updatable = false)
    private boolean active;

    @Column(name = "is_deleted", updatable = false)
    private boolean deleted;

    @Column(name = "two_factor_enabled", updatable = false)
    private boolean twoFactorEnabled;

    @Column(name = "failed_login_count")
    private int failedLoginCount;

    @Column(name = "lockout_end_at")
    private Instant lockoutEndAt;

    @Column(name = "last_login_at")
    private Instant lastLoginAt;

    @Column(name = "updated_at")
    private Instant updatedAt;

    /**
     * JPA için.
     */
    protected UserAccount() {
    }

    public Integer getId() {
        return id;
    }

    public String getUserName() {
        return userName;
    }

    public String getEmail() {
        return email;
    }

    public String getDisplayName() {
        return displayName;
    }

    public String getPasswordHash() {
        return passwordHash;
    }

    public void setPasswordHash(String passwordHash) {
        this.passwordHash = passwordHash;
    }

    public boolean isActive() {
        return active;
    }

    public boolean isDeleted() {
        return deleted;
    }

    public boolean isTwoFactorEnabled() {
        return twoFactorEnabled;
    }

    public int getFailedLoginCount() {
        return failedLoginCount;
    }

    public void setFailedLoginCount(int failedLoginCount) {
        this.failedLoginCount = failedLoginCount;
    }

    public Instant getLockoutEndAt() {
        return lockoutEndAt;
    }

    public void setLockoutEndAt(Instant lockoutEndAt) {
        this.lockoutEndAt = lockoutEndAt;
    }

    public Instant getLastLoginAt() {
        return lastLoginAt;
    }

    public void setLastLoginAt(Instant lastLoginAt) {
        this.lastLoginAt = lastLoginAt;
    }

    public Instant getUpdatedAt() {
        return updatedAt;
    }

    public void setUpdatedAt(Instant updatedAt) {
        this.updatedAt = updatedAt;
    }
}