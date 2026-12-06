// D549 (#89): RFC 9116 security.txt names the confirmed support address (D214) and stays valid.
const {test}=require('node:test'),assert=require('node:assert/strict');
const http=require('node:http'),net=require('node:net'),path=require('node:path');
const {spawn}=require('node:child_process'),{once}=require('node:events');
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
function get(port,host,url){return new Promise((resolve,reject)=>{const req=http.get({hostname:'127.0.0.1',port,path:url,headers:{Host:host,'X-Forwarded-Proto':'https'}},res=>{let body='';res.setEncoding('utf8');res.on('data',chunk=>body+=chunk);res.on('end',()=>resolve({status:res.statusCode,headers:res.headers,body}));});req.on('error',reject);req.setTimeout(1500,()=>req.destroy(new Error('Owned HTTP test timeout')));});}
test('security.txt is served anonymously with contact, future expiry and canonical URL',{timeout:45000},async()=>{
 const host='uat.swoovr.app',auth='auth-uat.swoovr.app';
 const reserve=net.createServer();await new Promise(r=>reserve.listen(0,'127.0.0.1',r));const port=reserve.address().port;await new Promise(r=>reserve.close(r));
 const cwd=path.resolve('src/Swoovr.Web');const child=spawn('dotnet',[path.join(cwd,'bin/Release/net10.0/Swoovr.Web.dll')],{cwd,env:{...process.env,ASPNETCORE_ENVIRONMENT:'Uat',ASPNETCORE_URLS:'http://127.0.0.1:'+port,Hosting__PublicOrigin:'https://'+host,AllowedHosts:host,Hosting__TrustedProxyNetworks:'127.0.0.1/32',Staff__LocalPasswords:'false',Prototype__Enabled:'false',Keycloak__RequireHttpsMetadata:'true',Keycloak__Authority:'https://'+auth+'/realms/swoovr-members',Keycloak__ClientId:'swoovr-web',Keycloak__ClientSecret:'fictional-private-security-txt-check',Api__BaseUrl:'https://api.example.test/','Logging__LogLevel__Default':'Warning'},stdio:'ignore'});
 try{
  let response;for(let n=0;n<150;n++){assert.equal(child.exitCode,null);try{response=await get(port,host,'/health/live');if(response.status===200)break;}catch{}await sleep(100);}
  assert.equal(response?.status,200);
  response=await get(port,host,'/.well-known/security.txt');
  assert.equal(response.status,200);
  assert.match(response.headers['content-type'],/^text\/plain/);
  const fields=Object.fromEntries(response.body.trim().split('\n').map(l=>{const i=l.indexOf(': ');return [l.slice(0,i),l.slice(i+2)];}));
  assert.equal(fields.Contact,'mailto:support@swoovr.com');
  assert.equal(fields.Canonical,'https://'+host+'/.well-known/security.txt');
  const expires=Date.parse(fields.Expires),now=Date.now();
  assert.ok(expires>now+170*864e5&&expires<now+366*864e5,'Expires must be in the future and under a year (RFC 9116 §2.5.5)');
  assert.ok(!/test|uat|development/i.test(response.body.replace(fields.Canonical,'')),'no environment notices');
  response=await get(port,host,'/security.txt');
  assert.equal(response.status,301);assert.equal(response.headers.location,'/.well-known/security.txt');
 }finally{if(child.exitCode===null){const ended=once(child,'exit');child.kill('SIGTERM');await Promise.race([ended,sleep(5000)]);if(child.exitCode===null&&child.signalCode===null){child.kill('SIGKILL');await ended;}}}
});
