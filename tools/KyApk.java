// Ký APK của Trình duyệt HD (chữ ký v2, đủ cho Android 7 trở lên) bằng thư viện apksig, không cần Android SDK.
// Chạy (JDK 17+ cần thêm --add-exports java.base/sun.security.x509=ALL-UNNAMED --add-exports java.base/sun.security.pkcs=ALL-UNNAMED --add-exports java.base/sun.security.util=ALL-UNNAMED):
// java -cp apksig-2.3.0.jar tools/KyApk.java <khóa.jks> <tệp mật khẩu> <bí danh> <vào.apk> <ra.apk>
// Khóa và mật khẩu KHÔNG nằm trong kho mã; giữ riêng ở máy / thư mục của chủ app.
import com.android.apksig.ApkSigner;
import com.android.apksig.ApkVerifier;
import java.io.File;
import java.io.FileInputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.KeyStore;
import java.security.PrivateKey;
import java.security.cert.X509Certificate;
import java.util.List;

public class KyApk {
    public static void main(String[] a) throws Exception {
        if (a.length != 5) {
            System.err.println("Cách dùng: KyApk <khóa.jks> <tệp mật khẩu> <bí danh> <vào.apk> <ra.apk>");
            System.exit(2);
        }
        char[] pass = new String(Files.readAllBytes(new File(a[1]).toPath()), StandardCharsets.UTF_8).trim().toCharArray();
        KeyStore ks = KeyStore.getInstance("PKCS12");
        try (FileInputStream in = new FileInputStream(a[0])) { ks.load(in, pass); }
        PrivateKey key = (PrivateKey) ks.getKey(a[2], pass);
        X509Certificate cert = (X509Certificate) ks.getCertificate(a[2]);
        ApkSigner.SignerConfig sc = new ApkSigner.SignerConfig.Builder("HD", key, List.of(cert)).build();
        new ApkSigner.Builder(List.of(sc))
            .setInputApk(new File(a[3]))
            .setOutputApk(new File(a[4]))
            .setV1SigningEnabled(false) // Android 7 trở lên (minSdk 24) chỉ cần chữ ký v2
            .setV2SigningEnabled(true)
            .setMinSdkVersion(24)
            .build()
            .sign();
        ApkVerifier.Result r = new ApkVerifier.Builder(new File(a[4])).build().verify();
        System.out.println("Ký xong: v1=" + r.isVerifiedUsingV1Scheme() + " v2=" + r.isVerifiedUsingV2Scheme() + " hợp lệ=" + r.isVerified());
        for (ApkVerifier.IssueWithParams e : r.getErrors()) System.out.println("Lỗi: " + e);
        if (!r.isVerified()) System.exit(1);
        java.security.MessageDigest md = java.security.MessageDigest.getInstance("SHA-256");
        StringBuilder sb = new StringBuilder();
        for (byte b : md.digest(cert.getEncoded())) sb.append(String.format("%02X", b));
        System.out.println("Chứng chỉ SHA-256: " + sb);
    }
}
