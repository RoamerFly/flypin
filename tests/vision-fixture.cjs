const http = require("node:http");
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const {createHash}=require("node:crypto");
const dir = process.argv[2];
const requests = [];
const server = http.createServer(async (req, res) => {
    try {
        let body = "";
        for await (const chunk of req) body += chunk;
        if(req.url==="/ocrtransapi/v2"){
            const form=new URLSearchParams(body);
            const q=form.get("q"), salt=form.get("salt"), time=form.get("curtime");
            assert.match(req.headers["content-type"], /application\/x-www-form-urlencoded/);
            assert.equal(form.get("from"),"auto");
            assert.equal(form.get("to"),"zh-CHS");
            assert.equal(form.get("type"),"1");
            assert.equal(form.get("signType"),"v3");
            assert.equal(form.get("appKey"),"flypin-youdao-fixture");
            assert.match(salt,/^[a-f0-9]{32}$/);
            assert.ok(Math.abs(Number(time)-Math.floor(Date.now()/1000))<60);
            const head=q.length<=20?q:q.slice(0,10)+q.length+q.slice(-10);
            const sign=createHash("sha256").update("flypin-youdao-fixture"+head+salt+time+"masked-test-password").digest("hex");
            assert.equal(form.get("sign"),sign);
            assert.equal([...form.values()].includes("masked-test-password"),false);
            fs.writeFileSync(path.join(dir,"translation-input.png"),Buffer.from(q,"base64"));
            res.setHeader("Content-Type","application/json; charset=utf-8");
            res.end(JSON.stringify({errorCode:"0", orientation:"Up", textAngle:"0",
                resRegions:[{tranContent:"绿色星空",boundingBox:"30,20,170,34"},
                            {tranContent:"第二段译文",boundingBox:"30,58,170,34"}]}));
            return;
        }
        const {model, messages} = JSON.parse(body);
        if(model==="custom-translation-fixture"){
            assert.equal(req.url,"/v1/chat/completions");
            assert.equal(req.headers.authorization,"Bearer translation-fixture");
            const [prompt,image]=messages[0].content;
            assert.match(prompt.text,/翻译成简体中文/);
            assert.equal(image.type,"image_url");
            fs.writeFileSync(path.join(dir,"custom-translation-input.png"),Buffer.from(image.image_url.url.split(",")[1],"base64"));
            res.setHeader("Content-Type","application/json; charset=utf-8");
            res.end(JSON.stringify({choices:[{message:{content:"自定义译文"}}]}));return;
        }
        if(model==="history-vision"){
            assert.equal(req.url,"/v1/chat/completions");
            assert.equal(messages[0].content,"只核对截图");
            const image=messages.at(-1).content.find(part=>part.type==="image_url");
            fs.writeFileSync(path.join(dir,"history-vision.png"),Buffer.from(image.image_url.url.split(",")[1],"base64"));
            res.setHeader("Content-Type","application/json; charset=utf-8");
            res.end(JSON.stringify({choices:[{message:{content:"已收到历史截图"}}]}));return;
        }
        if(model==="layout-translation"){
            assert.equal(req.url,"/v1/chat/completions");
            const [prompt,image]=messages[0].content;
            assert.match(prompt.text,/Translate the visible text into 简体中文/);
            fs.writeFileSync(path.join(dir,"translation-input.png"),Buffer.from(image.image_url.url.split(",")[1],"base64"));
            res.setHeader("Content-Type","application/json");
            res.end(JSON.stringify({choices:[{message:{content:"绿色星空"}}]}));return;
        }
        const i = requests.length;
        requests.push(messages);
        assert.equal(req.url, "/v1/chat/completions");
        assert.equal(model, "flypin-fixture");
        assert.equal(req.headers.authorization, "Bearer fixture-only");
        assert.equal(messages[0].content, "只给出答案");
        assert.equal(messages[0].role, "system");
        if (i < 2) {
            const turn = messages[messages.length-1];
            assert.equal(turn.role, "user");
            assert.equal(turn.content[0].text, "请回答这张截图中的问题。");
            const image = turn.content.find(x => x.type === "image_url").image_url.url;
            assert.ok(image.startsWith("data:image/png;base64,"));
            fs.writeFileSync(path.join(dir, "received-"+i+".png"), Buffer.from(image.split(",")[1], "base64"));
        }
        assert.equal(JSON.parse(body).stream,true);
        if (i === 0) {
            assert.equal(messages.length,2);
            res.setHeader("Content-Type","text/event-stream; charset=utf-8");
            res.write(": keepalive\r\n\r\n");
            res.write('data: {"choices":[{"delta":{"reasoning_content":"hidden"}}]}\r\n\r\n');
            res.write('data: {"choices":[{"delta":{"content":"4"}}]}\r\n\r\n');
            await new Promise(resolve => setTimeout(resolve,1600));
            fs.writeFileSync(path.join(dir,"first-finished.txt"),"done");
            res.end('data: {"choices":[{"delta":{"content":"2"}}]}\n\ndata: [DONE]\n\n');
            return;
        } else {
            assert.deepEqual(messages[1], requests[0][1]);
            assert.equal(messages[2].content, "42");
            if (i === 2 || i === 3) {
                assert.deepEqual(messages[3], requests[1][3]);
                assert.equal(messages[4].content, "15");
                assert.equal(messages[5].content, "把两次答案相加");
            }
        }
        fs.writeFileSync(path.join(dir,"count.txt"),String(requests.length));
        if (i >= 4 && i <= 6) {
            const content = messages.at(-1).content;
            const images = content.filter(part => part.type === "image_url");
            if (i === 4) {
                assert.equal(content[0].text, "粘贴截图");
                assert.equal(images.length, 1);
            } else {
                const vertical = i === 5;
                assert.match(content[0].text, vertical ? /读纵向长图.*从上到下/s : /读横向长图.*从左到右/s);
                assert.equal(images.length, 3);
            }
            const label = ["pasted", "long", "wide"][i-4];
            images.forEach((image, index) => fs.writeFileSync(path.join(dir, label+"-"+index+".png"),
                Buffer.from(image.image_url.url.split(",")[1],"base64")));
            if(i===4) {
                res.setHeader("Content-Type","text/event-stream");
                const frame=Buffer.from('data: {"choices":[{"delta":{"content":"已收到粘贴截图"}}]}\n\ndata: [DONE]\n\n');
                const point=frame.indexOf(Buffer.from("粘"))+1;
                res.write(frame.subarray(0,point));
                await new Promise(resolve=>setTimeout(resolve,70));
                res.write(frame.subarray(point,frame.indexOf("data: [DONE]")));
                await new Promise(resolve=>setTimeout(resolve,350));
                for(let n=0;n<20;n++) {
                    res.write("data: "+JSON.stringify({choices:[{delta:{content:"第"+(n+1)+"行回复，用于检查滚动位置。\n"}}]})+"\n\n");
                    await new Promise(resolve=>setTimeout(resolve,20));
                }
                res.end("data: [DONE]\n\n");
                return;
            }
            res.setHeader("Content-Type","application/json; charset=utf-8");
            res.end(JSON.stringify({choices:[{message:{content:["已收到粘贴截图","已收到纵向长图","已收到横向长图"][i-4]}}]}));
            return;
        }
        if (i===7) {
            assert.equal(messages.at(-1).content,"稍后回答");
            res.on("close",()=>fs.writeFileSync(path.join(dir,"aborted.txt"),"closed"));
            fs.writeFileSync(path.join(dir,"last-request.txt"),"started");
            return;
        }
        if(i===2){res.writeHead(503);res.end();return;}
        res.setHeader("Content-Type","application/json; charset=utf-8");
        res.end(JSON.stringify({choices:[{message:{role:"assistant",content:["42","15","","57"][i]}}]}));
    } catch(e) {
        fs.writeFileSync(path.join(dir,"fixture-error.txt"),String(e));
        res.writeHead(500);res.end();
    }
});
server.listen(0,"127.0.0.1",()=>fs.writeFileSync(path.join(dir,"port.txt"),String(server.address().port)));
