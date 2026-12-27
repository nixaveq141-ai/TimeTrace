# 可选的账号备份服务

服务器使用 Node 24。进入 server 运行 npm ci --ignore-scripts 和 node test.mjs。使用独立低权限账号 timetrace。systemd 单元见 server/timetrace.service，代码位于 /opt/timetrace/server，SQLite 位于 /var/lib/timetrace/history.sqlite。/etc/timetrace/smtp.env 由 root 管理并限制为 0600，包含 SMTP_HOST、SMTP_USER、SMTP_PASS、MAIL_FROM，使用 465 隐式 TLS。

首次部署时，在 root 专用的 /etc/timetrace 目录生成 backup-master.key。使用 openssl rand -out /etc/timetrace/backup-master.key 32 生成 32 字节二进制随机密钥，权限设为 0600。仅在确认没有既有主密钥和备份库时生成。systemd 通过 LoadCredential 将主密钥交给进程。将主密钥加密备份至独立位置并定期验证恢复。保留原主密钥，重装、恢复数据库或轮换 SMTP 凭据时无需生成新主密钥。此前 AWS KMS 包装的密钥需要单独迁移，此版本不能直接打开。

服务端接收快照，每个账号独立生成数据密钥，使用 AES-256-GCM 加密快照。服务器主密钥使用 AES-256-GCM 包装数据密钥，绑定账号 ID。SQLite 保存加密数据、包装后的密钥、邮箱与 scrypt 密码摘要。邮箱重置只更新登录凭据。主密钥和数据库一并泄露时，备份可被解密。

服务只监听 127.0.0.1:8787。配置 HTTPS 反向代理、有效证书、按客户端 IP 限流和 256 MiB 请求上限，关闭请求正文落盘缓存与敏感日志。以 NGINX 为例，可按 $binary_remote_addr 配置 limit_req_zone，在代理位置启用相应 limit_req，并设置 client_max_body_size 256m、proxy_http_version 1.1、proxy_request_buffering off、proxy_buffering off。代理必须用 proxy_set_header X-TimeTrace-Client-IP $remote_addr 覆盖客户端同名请求头，确认后才能在后端设置 TRUST_LOCAL_PROXY=1。后端只在开启该选项且连接来自本机 IPv4 回环时接受单个有效 IP，否则按连接来源计量。上游另有代理时，应先配置其可信地址范围，再使用已核实的客户端 IP。 [NGINX 限流](https://nginx.org/en/docs/http/ngx_http_limit_req_module.html) · [NGINX 代理指令](https://nginx.org/en/docs/http/ngx_http_proxy_module.html)

后端按备份、邮件、登录与验证、轻量会话分配独立并发槽，分别为 1、2、2、32。来源及账号限额返回 429，并给出 Retry-After；服务繁忙返回 503。邮箱发送预算、登录预算及验证码校验尝试分开。SMTP 不可用时，已有会话和备份服务仍可启动。验证码驻内存，重发失败保留仍有效的旧码。SQLite 仅保存会话令牌摘要，会话跨服务重启保留，主动退出或密码重置时撤销。停机停止接收新工作，最多等待 35 秒收尾，systemd 停止超时为 40 秒。

新快照在独立线程内分块加密写入 SQLite，事务提交后替换原副本。旧格式可读；升级后请保留可回滚的服务和数据库快照，旧服务无法读取新版写入的分块备份。256 MiB 仍是上限。可运行 node server/capacity.mjs 测量部署机器上的 RSS、事件循环延迟和会话请求耗时。Windows 本机单份合成负载中，旧版峰值 RSS 2374 MiB、最长会话响应 1389 ms，新版测得 1198 MiB 和 160 ms。实机上线前请按实际并发、CPU、内存和 SQLite 日志磁盘余量复测。
注册和重置接受 6 至 256 个字符的密码。桌面注册和重置要求再次输入密码并在客户端检查一致性。
注册及密码重置共用每邮箱 120 秒的验证码重发间隔。SQLite 持久化冷却期限，提前请求返回 429 和 Retry-After，桌面端显示倒计时。

## 删除用户的云备份

桌面端在「设置 → 账号与云备份」提供「删除云备份」。确认后只删除当前登录账号在活动数据库中的快照。账号、本地历史、已下载的恢复文件及其他账号不受影响。同一请求可安全重试，删除后下载接口返回 404。SQLite 开启 secure_delete 清理删除记录占用的页内容。独立保管的灾备副本可能仍含删除前的数据，须限定访问与保留期限。恢复较旧快照时，应核实恢复点之后的删除请求并在重新开放前处理。

## 服务器灾备

在受控的 root 会话中使用 SQLite 在线备份接口创建一致快照。以下命令创建同机暂存文件，需另行加密转移到服务器外。暂存路径由 mktemp 创建，退出前应确认独立备份可读并按运维流程清理暂存文件。

```sh
umask 077
snapshot_dir=$(mktemp -d /root/timetrace-backup.XXXXXXXX)
/usr/local/bin/node --input-type=module -e '
  import { DatabaseSync, backup } from "node:sqlite";
  const db = new DatabaseSync("/var/lib/timetrace/history.sqlite", { readOnly: true });
  try { await backup(db, process.argv[1]); } finally { db.close(); }
' "$snapshot_dir/history.sqlite"
```

记录快照时间和对应的主密钥版本。原始主密钥位于 /etc/timetrace/backup-master.key，单独加密备份到独立位置。数据库快照与其解密所需的主密钥分开保管。SMTP 配置和 systemd 单元按部署流程单独准备。

先在隔离目录还原两个文件，对 SQLite 执行 PRAGMA integrity_check，用正确主密钥验证测试账号的快照可读取。正式恢复应安排维护窗口，停止应用，保留现有数据库、侧车文件和主密钥作为回滚副本。在已经验证的离线还原副本上执行 node server/prepare-restored-database.mjs --invalidate-all-credentials <备份数据库路径>。此步骤撤销还原副本中所有会话并作废恢复点的密码，用户须先通过邮件重置再登录。请先保留原始快照，确认传入的是离线还原副本。检查回滚副本妥当后，将验证过的数据库放入 /var/lib/timetrace/history.sqlite，归 timetrace 用户且权限 0600。确保旧的 SQLite 侧车文件没有与还原库混用。按原权限还原主密钥，再启动服务并验证邮件重置、账号登录及备份读取。

运行 node server/test.mjs 可复现隔离演练。它创建合成账号和快照，使用 SQLite 在线备份 API 导出，复制快照与独立主密钥到新路径并移除原测试库，检查恢复库完整性，验证错误主密钥无法解密，最后用恢复的主密钥读回相同内容。

### 已验证的加密导出

Ubuntu 可使用免费 age 将 SQLite 一致快照和原 32 字节主密钥分别加密到两个不同的 age 公钥。公钥可交给服务器，解密私钥应由备份负责人在服务器外保管。验证时，对照服务器原件的 SHA-256 与受控环境内存中回读的明文 SHA-256，临时明文快照应在导出后清除。

使用 Windows DPAPI 保管 age 私钥时，通常需要原 Windows 用户和设备才能解锁。复制 .age 文件及 DPAPI 文件不能替代可移机的恢复安排。若要防 Windows 电脑也丢失，应另行将 age 私钥加密存入独立且可恢复的位置，并验证在另一台设备可解密。

### R2 定时异地备份

在 Ubuntu 安装 age 和 rclone。使用仅授权指定私有桶的 R2 凭据配置 rclone 远端 tt-r2，配置路径 /etc/timetrace/r2.conf，归 root 并设 0600。将 R2_BUCKET、DATABASE_RECIPIENT、MASTER_KEY_RECIPIENT 写入 /etc/timetrace/r2-backup.env，其中两个 age 收件人公钥须对应分别保管的解密私钥。

安装 server/r2-backup.sh 到 /opt/timetrace/server/，以及 server/timetrace-r2-backup.service、server/timetrace-r2-backup.timer 到 /etc/systemd/system/。首次运行时，在受控 root 会话中载入并导出上述环境变量，再执行 r2-backup.sh --include-master-key。此命令验证主密钥密文和数据库密文后，才在 manifests/ 发布配对清单并更新本机密钥对象引用。恢复时使用同一份完成清单中的两条对象路径。后续定时导出也生成完成清单，并引用已核验的密钥对象。更换主密钥或收件人前暂停定时器，完成受控导出后再恢复调度。两个收件人必须不同。定时器每天 UTC 03:00 在线生成 SQLite 一致快照，验证完整性、加密上传，并下载核对密文 SHA-256。首次手动执行 systemctl start timetrace-r2-backup.service 验证成功后，可执行 systemctl enable --now timetrace-r2-backup.timer。查看结果使用 journalctl -u timetrace-r2-backup.service。定时任务以 timetrace 身份运行，systemd 单独提供 R2 配置和已核验密钥对象引用，日常任务无需主密钥文件。明文暂存目录位于 /run 并限制访问，由脚本退出钩子和 systemd 清理。部署前预留足够的 /run 空间。服务器停机期间无法导出，恢复以最近一次成功上传为准。

在 R2 控制台为 database/ 前缀配置 7 天过期规则。脚本只创建新对象，不会主动删除历史。manifests/ 应与 database/ 使用相同保留期限，keys/ 不应套用短期过期规则。未生成完成清单的对象不用于恢复。当前配套的私钥受原 Windows 账户 DPAPI 保护，若需在 Windows 设备丢失后恢复，须另行备妥可移机的私钥副本。

可移机恢复副本可用 age 口令模式保护。解锁该副本后得到两条 age 私钥，分别对应数据库快照和服务器主密钥。恢复时只在可信设备上解锁，口令与副本分开保管；不需要原 Windows 的 DPAPI。副本不应与云端密文保存在同一个账号内。正式恢复后清理临时明文私钥文件。

## 桌面端自动云备份

从云备份恢复时，桌面端将响应直接写入临时文件，按实际收到的字节校验 256 MiB 上限。下载期间可取消，下载完成后进入备份核验。临时文件在操作结束时清理，只有核验成功才创建待恢复任务。

手动上传和下载可取消，已知总大小时显示传输进度。取消等待时，服务器可能已经完成上传，可查看云端快照确认。账号设置区分在线验证、网络不可用、限流、服务故障和登录失效。本机历史在本次会话中仍可使用。连接失败或服务限流后会自动复核账号，自动上传在确认登录有效后恢复调度。

本地恢复失败后仍视为待恢复，自动上传保持暂停，直到恢复成功或用户取消待恢复。

在「设置 → 账号与云备份」手动开启「每天自动上传云备份」并确认覆盖范围。默认关闭，授权在当前 Windows 用户的本地历史库旁按账号独立保存。首次到期约一分钟内执行，之后从最近成功上传起间隔 24 小时。退出托盘期间不会运行，重新打开后到期会补传；保持托盘运行时仍可备份。网络失败通常在 30 分钟后再试，登录失效须重新登录。待恢复任务存在时暂停自动上传。手动上传成功也会重置下次自动上传时间。

每次上传完整快照，当前账号只保留最近上传的一份。同一账号在不同电脑上开启自动备份会互相替换云快照，适合选定一台主要电脑执行。关闭开关不删除已上传副本。在本机删除云备份会先关闭本机的自动上传。R2 定时灾备仍以服务器当时已有的数据生成快照。
