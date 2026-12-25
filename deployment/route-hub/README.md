# NEXT 创意工坊

新页面使用 /next/ 和 /api/next/。应用基于现有 v92 服务镜像，沿用原有账号 Cookie、用户 ID、管理员和诊断包接口。旧首页继续由 v92 提供。新线路、文件夹、互动和插件包保存在数据卷 next-hub 子目录。

## 构建与隔离验证

先按集成版要求安装 web 的锁定依赖。在仓库根目录运行以下命令。

```powershell
node deployment/route-hub/build.cjs
Set-Location deployment/route-hub
tar -cf candidate.tar Dockerfile next_main.py next_hub.py next_validation.py site/hub.js site/hub.css site/index.html
```

将归档解到独立构建目录。在服务器上复用已发布的 site/felis.webp 和 site/sprout-valley.webp，或用 Pillow 将旧服务的 basemaps/felis.jpg、basemaps/sprout_valley.jpg 缩至最长边 2048，按质量 82 转为对应 WebP。构建上下文只包含上述文件。基础镜像需要包含 v92 的 app 和 static，固定在已验证的 v92 标签。不要把生产环境变量、用户数据或本机线路放进上下文。

```sh
docker build -t apap-route-hub:next-candidate .
docker run -d --name apap-next-check -p 127.0.0.1:18091:8080 --tmpfs /data:rw,size=256m \
  -e DATA_DIR=/data -e SESSION_SECRET="$(openssl rand -hex 32)" apap-route-hub:next-candidate
```

将本机 IPv6 回环端口 19091 转发到服务器 127.0.0.1 的 18091。确认目标为一次性测试容器后，使用带 requests 的 Python 运行 smoke.py。脚本会注册临时账号和写入测试资源，只能用于新建的隔离数据卷。完成后删除测试容器。

## 发布与回滚

1. 保存原 Compose 文件和运行镜像标签，在受限备份目录中用 SQLite backup API 为 hub.db 和已存在的 next-hub/resources.db 创建一致性快照，保存已有 ZIP。检查快照 quick_check。
2. 将通过验证的同一镜像标记为独立版本。将构建目录保留在 next-releases 下。只修改 apap-route-hub 的 build、image 和 pull_policy，保留原端口、网络、环境变量和挂载。运行 docker compose config -q。
3. 执行 docker compose up -d --no-build --no-deps apap-route-hub。检查原首页、/api/config、/next/、脚本、样式、两张底图、/api/next/health 和 /api/next/resources。未登录请求 /api/next/resources?manage=true 应返回 403。另行在正常浏览器及桌面客户端验证公网访问。
4. 如需回滚，恢复上一步备份的 Compose 文件，确认原镜像标签仍指向备份记录中的镜像，再次仅重建 apap-route-hub 服务。保留 next-hub 数据。正常版本回退无需覆盖用户数据库。

## 客户端边界

独立 WebView 只接收指定页面发出的 ready、choose 和 import 消息。用户先在客户端选择本机线路，再确认公开发布。下载线路会在本地重新校验并保存为副本。插件页支持管理员发布 NEXT 声明式 ZIP，用户下载后在「创意工坊 → 已安装」中手动导入。
