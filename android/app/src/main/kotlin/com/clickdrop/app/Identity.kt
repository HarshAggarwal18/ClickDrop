package com.clickdrop.app

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import com.clickdrop.core.DeviceIdentity
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.SecureRandom
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.security.auth.x500.X500Principal

/**
 * The phone's identity: an EC P-256 key generated inside Android Keystore (secure hardware on Galaxy phones).
 * The private key never leaves it, so the identity can't be copied off the phone.
 */
object AndroidIdentity {
    private const val ALIAS = "clickdrop-device-v1"

    fun loadOrCreate(alias: String = ALIAS): DeviceIdentity {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        if (!ks.containsAlias(alias) || ks.getCertificate(alias) == null) create(alias)
        return DeviceIdentity(ks, alias)
    }

    private fun create(alias: String) {
        val now = System.currentTimeMillis()
        val spec = KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY)
            .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
            // TLS signs with a SHA-2 digest (TLS 1.3) or a precomputed hash (TLS 1.2).
            .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512)
            .setCertificateSubject(X500Principal("CN=ClickDrop"))
            .setCertificateSerialNumber(BigInteger(64, SecureRandom()).abs().add(BigInteger.ONE))
            .setCertificateNotBefore(Date(now - 24L * 3600 * 1000))
            .setCertificateNotAfter(Date(now + 30L * 365 * 24 * 3600 * 1000))
            .build()
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore").apply {
            initialize(spec)
            generateKeyPair()
        }
    }
}
