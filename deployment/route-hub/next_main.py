from fastapi import Request
from fastapi.responses import JSONResponse, RedirectResponse
from fastapi.middleware.gzip import GZipMiddleware
from fastapi.staticfiles import StaticFiles

from app.main import app
from app.next_hub import init_next_hub, router

init_next_hub()


@app.middleware("http")
async def next_boundary(request: Request, call_next):
    path = request.url.path
    if path.startswith("/api/next/") and request.method not in ("GET","HEAD"):
        if request.headers.get("x-apap-next") != "1":
            return JSONResponse({"detail":"请通过资源工坊操作"},403)
        limit = 51 if path == "/api/next/packs" else 10
        size = request.headers.get("content-length","")
        if not size.isdigit() or int(size) > limit*1024*1024:
            return JSONResponse({"detail":"上传内容过大"},413)
    result = await call_next(request)
    if path.startswith("/api/next/"):
        result.headers["Cache-Control"] = "private, no-store"
    if path.startswith("/next/"):
        result.headers["Content-Security-Policy"] = ("default-src 'self'; object-src 'none'; base-uri 'none'; "
                                                    "frame-ancestors 'none'; style-src 'self' 'unsafe-inline'")
        result.headers["Cache-Control"] = "public, max-age=86400" if path.endswith(".webp") else "no-cache"
        result.headers["X-Content-Type-Options"] = "nosniff"
    return result


# Keep the existing v92 SPA fallback last.
fallback = next(r for r in app.router.routes if getattr(r,"path","")=="/{full_path:path}")
app.router.routes.remove(fallback)
app.include_router(router)


@app.get("/next")
def next_root():
    return RedirectResponse("/next/")


app.mount("/next", GZipMiddleware(StaticFiles(directory="/app/next", html=True), minimum_size=1024), name="next-resources")
app.router.routes.append(fallback)
