# デモ環境

本番環境を用意せずに NextMQTT を試すための、単一ノードで権限を絞ったインスタンスです。
匿名クライアントは `demo/#` だけを使え、ダッシュボードには管理者パスワードが必要です。
ストレージはメモリのみなので、コンテナを作り直すとすべて失われます。

## GitHub Codespaces

[リポジトリを Codespace で開く](https://codespaces.new/cn-cam/next-mqtt)。
Devcontainer が最初の起動時に `deploy/demo/docker-compose.yml` をビルドして起動します。

- ダッシュボード: 転送ポート 8080、ユーザー `admin`、パスワード `nextmqtt-demo`。
- MQTT over WebSocket: ポート 8083、パス `/mqtt`。
- MQTT over TCP: ポート 1883、Codespace のターミナル内だけから到達できます。

Codespace の外から接続するには、Ports タブで 8083 の転送アドレスをコピーし、
`wss://<アドレス>/mqtt` を使います。Codespaces のポートは既定で非公開です。公開して
よいデモのときだけ public に変更してください。

## 実行内容

| ポート | 用途 |
| --- | --- |
| 1883 | MQTT over TCP、Codespace または Docker ネットワーク内のみ |
| 8080 | ダッシュボードと管理 API |
| 8083 | MQTT over WebSocket、パス `/mqtt` |

匿名アクセスは ACL とレート制限で制限されます。

- 発行と購読は `demo/#` のみ。それ以外は拒否されます。
- IP あたり毎秒 10 CONNECT、バースト 20。
- クライアントあたり毎秒 20 PUBLISH、バースト 40。
- 最大パケット 64 KiB、セッションあたりキュー 200 件。

## 試す

ダッシュボードを開き、Debugger ページで任意のクライアント ID を使って
`wss://<アドレス>/mqtt` に接続します。`demo/#` を購読し、`demo/hello` に発行します。

Codespace のターミナルでは NextMQTT CLI も使えます。

```bash
curl -L -o nextmqtt.tar.gz \
  https://github.com/cn-cam/next-mqtt/releases/latest/download/nextmqtt-linux-x64.tar.gz
tar -xzf nextmqtt.tar.gz -C .
./cli/nextmqtt sub --host 127.0.0.1 --topic 'demo/#' --qos 1
./cli/nextmqtt pub --host 127.0.0.1 --topic demo/hello --message hi --qos 1
```

## 公開デモ

ブローカーのポートを公開せず MQTT over WebSocket だけを出す場合は、公開用オーバーライド
を使います。Caddy が TLS を終端し、`/mqtt` を WebSocket リスナーへ転送します。
ダッシュボードはホストのループバックに残り、SSH トンネルでアクセスします。

```bash
DEMO_HOST=demo.example.com \
NEXTMQTT_ADMIN_PASSWORD='<strong-password>' \
docker compose -f deploy/demo/docker-compose.yml \
               -f deploy/demo/docker-compose.public.yml up -d
```

ホストのファイアウォールでは 80/443（と SSH）だけを許可します。ダッシュボードはホストの
`http://127.0.0.1:8080` で、たとえば
`ssh -L 8080:127.0.0.1:8080 user@host` 経由で開きます。

## セキュリティ上の注意

- デモは本番向けに強化されていません。メモリ保存、匿名アクセス、公開された既定
  パスワードを使います。
- 公開する前に `NEXTMQTT_ADMIN_PASSWORD` を変更してください。公開用オーバーライドは
  この変数がないと起動しません。
- ポート 8080 を公開しないでください。管理 API はクライアントを切断し、ブローカーの
  状態を変更できます。
- Codespaces のポートは可視性を変更するまで非公開です。
