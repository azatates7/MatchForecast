package com.matchforecast.backendv2.account;

import java.util.Optional;

import org.springframework.data.jpa.repository.JpaRepository;

/**
 * Users tablosu erişimi.
 */
public interface UserAccountRepository extends JpaRepository<UserAccount, Integer> {

    /**
     * Kullanıcı adına göre (v1 adları küçük harfle saklar) kullanıcıyı bulur.
     *
     * @param userName Küçük harfli kullanıcı adı
     * @return Kullanıcı
     */
    Optional<UserAccount> findByUserName(String userName);

    /**
     * E-postaya göre (v1 e-postaları küçük harfle saklar; sütun benzersiz) kullanıcıyı bulur.
     *
     * @param email Küçük harfli e-posta
     * @return Kullanıcı
     */
    Optional<UserAccount> findByEmail(String email);
}