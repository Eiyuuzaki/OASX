import com.oas.oasx.mobile.data.TransferApi;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.Base64;

// 直接调用 assembleDebug 生成的生产类，不复制 JSON 构造算法，也不配置网络地址。
public final class TransferBodyProbe {
    public static void main(String[] args) throws Exception {
        Method build = Arrays.stream(TransferApi.class.getDeclaredMethods())
            .filter(m -> m.getName().startsWith("buildImportBody$") && m.getParameterCount() == 4)
            .findFirst().orElseThrow();
        BufferedReader input = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.UTF_8));
        String line;
        while ((line = input.readLine()) != null) {
            String[] parts = line.split("\\|", 2);
            String raw = new String(Base64.getDecoder().decode(parts[1]), StandardCharsets.UTF_8);
            try {
                Object result;
                if (parts[0].equals("send-task")) {
                    result = TransferApi.INSTANCE.importTask("目标配置", "任务", raw, null);
                } else if (parts[0].equals("send-config")) {
                    result = TransferApi.INSTANCE.importConfig(raw, "新配置", null);
                } else {
                    result = build.invoke(TransferApi.INSTANCE,
                        parts[0].equals("task") ? "目标配置\"\\中文" : null,
                        "新配置\"\\中文", "任务\"\\中文", raw);
                }
                System.out.println("OK:" + Base64.getEncoder().encodeToString(
                    result.toString().getBytes(StandardCharsets.UTF_8)));
            } catch (Exception ex) {
                Throwable cause = ex instanceof InvocationTargetException && ex.getCause() != null
                    ? ex.getCause() : ex;
                System.out.println("REJECT:" + cause.getClass().getName() + ":" + singleLine(cause.getMessage()));
            }
        }
    }

    private static String singleLine(String message) {
        if (message == null) return "";
        String result = message.replace('\n', ' ').replace('\r', ' ');
        return result.length() > 200 ? result.substring(0, 200) : result;
    }
}
