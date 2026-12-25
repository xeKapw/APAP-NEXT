import hashlib
import io
import json
import re
import zipfile
import zlib

from fastapi import HTTPException


def pick(obj, fields):
    if not isinstance(obj, dict):
        raise ValueError()
    return {key: obj[key] for key in fields.split() if key in obj and obj[key] is not None}


def position(point):
    result = pick(point, "x y z")
    for axis in ("x", "y"):
        if type(result[axis]) not in (int, float) or not 0 <= result[axis] < 8192 * .256348:
            raise ValueError()
    return result


def clean_route(raw):
    try:
        route = pick(raw, "name mapId mapVersion purpose loop flight flightReference spatialVersion previewOnly farmVersion")
        purpose = route.setdefault("purpose","patrol")
        if raw.get("flightSurvey") or route["mapId"] not in ("sprout-valley","felis") or purpose not in ("patrol","farm_shiny","farm_mixed"):
            raise ValueError()
        if not all(isinstance(route[k],str) and 0 < len(route[k].strip()) <= 100 for k in ("mapVersion","name")):
            raise ValueError()
        if not isinstance(raw["points"], list) or not 1 <= len(raw["points"]) <= 4096:
            raise ValueError()
        if raw.get("defaults"):
            route["defaults"] = pick(raw["defaults"], "aboveGround radius tolerance")
        if raw.get("boundary"):
            route["boundary"] = list(map(position,raw["boundary"]))
        for k in ("fences","roads"):
            route[k] = [list(map(position,line)) for line in raw.get(k) or []]
        points = []
        ids = set()
        for p in raw["points"]:
            point = pick(p, "pointId kind radius layer travel interaction height altitudeSeconds altitudeMode bossName bossLocale altitude dwellSeconds calibrateGround stationaryAltitude holdMeters autoHold autoPass")
            point.update(position(p))
            if point.get("kind","stop") not in ("stop","pass","takeoff","land","interact") or point.get("travel","ground") not in ("ground","air"):
                raise ValueError()
            if purpose == "farm_mixed":
                if route["farmVersion"] != 1 or not point["pointId"] or point["pointId"] in ids:
                    raise ValueError()
                ids.add(point["pointId"])
            if p.get("teleport"):
                point["teleport"] = position(p["teleport"])
            for k in ("vertical","holdTarget"):
                if p.get(k):
                    point[k] = pick(p[k], "tolerance aboveGround z")
            if p.get("actions"):
                point["actions"] = [pick(action,"kind seconds mode automatic holdMeters") for action in p["actions"]]
            if p.get("station"):
                site = p["station"]
                point["station"] = pick(site,"seconds soft hard mode laps bossCampKills bossRespawnS bossDailyLimit closedSweep search combat")
                for k in ("inner","outer","sweep"):
                    if site.get(k):
                        point["station"][k] = list(map(position,site[k]))
            points.append(point)
        route.update(points=points, id="", revision=1)
        if len(json.dumps(route,ensure_ascii=False,allow_nan=False).encode()) > 1500000:
            raise HTTPException(413,"单条线路超过 1.5 MB")
        return route
    except (ValueError, TypeError, KeyError, AttributeError, OverflowError, RecursionError):
        raise HTTPException(422,"请检查线路格式、地图和坐标")


def valid_name(name):
    return (isinstance(name,str) and re.fullmatch(r"[a-zA-Z0-9_.-]{1,96}",name)
            and name[0] != "." and name[-1] != "."
            and not re.fullmatch(r"con|prn|aux|nul|com\d|lpt\d",name.split(".")[0],re.I))


def read_pack(data):
    try:
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            files = archive.infolist()
            if not 2 <= len(files) <= 512 or sum(f.file_size for f in files) > 192*1024*1024:
                raise ValueError()
            if len(set(f.filename.lower() for f in files)) != len(files) or archive.getinfo("manifest.json").file_size > 512*1024:
                raise ValueError()
            spec = json.loads(archive.read("manifest.json"))
            kind = spec["type"]
            patterns = {"playlist":r"playlist\.json|routes/.+\.json","route":r"routes/.+\.json",
                        "map":r"atlas\.(png|json)", "strategy":r"strategy\.json",
                        "visual":r"visual/(common|zh-CN|ja-JP)/.+\.(json|jpe?g|png)"}
            if spec["game"] != "azur-promilia" or not valid_name(spec["id"]) or kind not in patterns:
                raise ValueError()
            for key in ("minHost","version","maxHost"):
                if key=="maxHost" and spec.get(key) is None:
                    continue
                if not re.fullmatch(r"\d{1,9}(\.\d{1,9}){1,3}",spec[key]):
                    raise ValueError()
            if len(spec.get("description","")) > 1800 or not spec["author"].strip() or not 1 <= len(spec["title"].strip()) <= 100 or not isinstance(spec.get("description",""),str):
                raise ValueError()
            expected = spec["files"]
            if not isinstance(expected,dict) or set(expected) != set(archive.namelist())-{"manifest.json"}:
                raise ValueError()
            if not {"playlist":{"playlist.json"},"map":{"atlas.json","atlas.png"}}.get(kind,set()) <= set(expected):
                raise ValueError()
            for f in files:
                path = f.filename
                if f.orig_filename != path or f.flag_bits & 1 or (f.external_attr >> 28) == 10:
                    raise ValueError()
                if path=="manifest.json":
                    continue
                if len(path)>200 or not all(map(valid_name,path.split("/"))) or not re.fullmatch(patterns[kind],path):
                    raise ValueError()
                with archive.open(f) as stream:
                    if hashlib.file_digest(stream,"sha256").hexdigest() != expected[path].lower():
                        raise ValueError()
            return spec
    except (KeyError,ValueError,TypeError,RuntimeError,AttributeError,zipfile.BadZipFile,zlib.error,RecursionError,EOFError):
        raise HTTPException(422,"无效的 NEXT 资源包，请检查清单、文件路径及 SHA-256")
