# TLS 1.3-only OpenSSL front: "auth" answers one xiloader JSON login, other ports forward to a plain port.
import asyncio, json, ssl, sys
cert, key, auth_port = sys.argv[1], sys.argv[2], int(sys.argv[3])
routes = [tuple(map(int, a.split(':'))) for a in sys.argv[4:]]
ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
ctx.minimum_version = ctx.maximum_version = ssl.TLSVersion.TLSv1_3
ctx.load_cert_chain(cert, key)
async def auth(r, w):
    try:
        req = json.loads(await r.read(4096))
        ok = req['version'][:2] == [3, 0]
        w.write(json.dumps({'result': 1, 'account_id': 1000, 'session_hash': list(range(1, 17))} if ok else {'error_message': 'bad version'}).encode())
        await w.drain()
    except Exception as e: print('auth:', repr(e), flush=True)
    w.close()
async def pump(r, w):
    try:
        while (b := await r.read(4096)):
            w.write(b); await w.drain()
    except Exception as e: print('pump:', repr(e), flush=True)
    finally: w.close()
def forward(port):
    async def h(r, w):
        print('TLS accepted', w.get_extra_info('cipher'), 'for', port, flush=True)
        r2, w2 = await asyncio.open_connection('127.0.0.1', port)
        await asyncio.gather(pump(r, w2), pump(r2, w))
    return h
async def main():
    print(ssl.OPENSSL_VERSION, flush=True)
    await asyncio.start_server(auth, '127.0.0.1', auth_port, ssl=ctx)
    for a, b in routes: await asyncio.start_server(forward(b), '127.0.0.1', a, ssl=ctx)
    print('READY', flush=True)
    await asyncio.Event().wait()
asyncio.run(main())
