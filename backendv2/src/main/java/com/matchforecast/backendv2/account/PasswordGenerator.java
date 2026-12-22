package com.matchforecast.backendv2.account;

import java.security.SecureRandom;

/**
 * Kriptografik olarak güvenli rastgele şifre; v1'deki PasswordGenerator ile aynı kurallar.
 * Her şifrede en az bir büyük harf, küçük harf, rakam ve sembol bulunur. Karışabilen karakterler (0/O, 1/l/I) yoktur.
 */
public final class PasswordGenerator {

    public static final int MIN_LENGTH = 8;
    public static final int MAX_LENGTH = 128;

    static final String UPPER = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    static final String LOWER = "abcdefghijkmnopqrstuvwxyz";
    static final String DIGITS = "23456789";
    static final String SYMBOLS = "!@#$%^&*-_=+?";
    private static final String ALL = UPPER + LOWER + DIGITS + SYMBOLS;

    private static final SecureRandom RANDOM = new SecureRandom();

    private PasswordGenerator() {
    }

    /**
     * @param length Uzunluk (MIN_LENGTH - MAX_LENGTH)
     * @return Rastgele şifre
     */
    public static String generate(int length) {
        if (length < MIN_LENGTH || length > MAX_LENGTH) {
            throw new IllegalArgumentException("Password length must be between " + MIN_LENGTH + " and " + MAX_LENGTH + ".");
        }

        char[] characters = new char[length];
        // Her gruptan bir karakter garanti; kalanlar tüm kümeden. Sonra karıştırılır ki garanti karakterler hep başta olmasın.
        characters[0] = pick(UPPER);
        characters[1] = pick(LOWER);
        characters[2] = pick(DIGITS);
        characters[3] = pick(SYMBOLS);
        for (int i = 4; i < length; i++) {
            characters[i] = pick(ALL);
        }

        for (int i = length - 1; i > 0; i--) {
            int other = RANDOM.nextInt(i + 1);
            char swapped = characters[i];
            characters[i] = characters[other];
            characters[other] = swapped;
        }

        return new String(characters);
    }

    private static char pick(String set) {
        return set.charAt(RANDOM.nextInt(set.length()));
    }
}
