// Owned local integration/preview harness. See docs/delivery/evidence/2026-11-01-admin-redesign/README.md.
// Never takes ports, resets Docker or writes the shared private configuration.
const net=require('node:net');
const fs=require('node:fs/promises'),{execFile,spawn}=require('node:child_process'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const path=require('node:path');
const root=path.resolve(__dirname,'../..');
// D501: each scenario's suite comes from the one registry (adminScenario in tests/browser-suites.cjs).
const scenario=name=>path.join(root,require('../browser-suites.cjs').adminScenario(name));
const privateConfig=process.env.SWOOVR_ADMIN_TEST_ENV;
if(!privateConfig||!path.isAbsolute(privateConfig))throw Error('Set SWOOVR_ADMIN_TEST_ENV to the existing managed local docker.env absolute path.');
const currentPublish=process.env.SWOOVR_ADMIN_TEST_PUBLISH;
const baselinePublish=process.env.SWOOVR_ADMIN_BASELINE_PUBLISH||currentPublish;
if(!currentPublish)throw Error('Supply SWOOVR_ADMIN_TEST_PUBLISH; see evidence README.');
const run=(c,a,e={})=>new Promise((res,rej)=>execFile(c,a,{cwd:root,env:{...process.env,...e},maxBuffer:8e6},(err,out,stderr)=>err?rej(new Error(c+': '+stderr.slice(-1200))):res(out.trim())));
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
(async()=>{
 // Refuse occupied ports; never take over an existing host.
 for(const port of [15880,15882,15883]){const probe=net.createServer();await new Promise((resolve,reject)=>{probe.once('error',reject);probe.listen(port,'127.0.0.1',resolve)});await new Promise(resolve=>probe.close(resolve));}
 const raw=await fs.readFile(privateConfig,'utf8');
 const config=Object.fromEntries(raw.split('\n').filter(l=>/^[A-Z0-9_]+=/.test(l)).map(l=>{const i=l.indexOf('=');return[l.slice(0,i),l.slice(i+1).replace(/^['"]|['"]$/g,'')]}));
 const db='swoovr_admin_design_'+crypto.randomBytes(8).toString('hex'),clientId='swoovr-admin-design-'+crypto.randomBytes(5).toString('hex'),secret=crypto.randomBytes(32).toString('hex');
 const email=clientId+'@example.test',password=crypto.randomBytes(24).toString('hex');
 // Registration changes are Root-only: this owned fixture signs in with actual password + seeded TOTP evidence.
 // Staff sign-in now asks for a one-time code in every scenario (staff realm), so every fixture gets a seeded TOTP credential.
 const otpSecret=Array.from(crypto.randomBytes(32),n=>'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'[n&31]).join('');
 let lastOtpStep=-1;
 const sql=q=>run('docker',['exec','swoovr-platform-postgres-1','psql','-p','5433','-U','swoovr','-d',db,'-v','ON_ERROR_STOP=1','-tAc',q]);
 let userId,clientUuid,token,edge,ownedMedia;const children=[];
 const authenticate=async()=>{const response=await fetch('http://localhost:8180/realms/master/protocol/openid-connect/token',{method:'POST',body:new URLSearchParams({grant_type:'password',client_id:'admin-cli',username:'local-bootstrap',password:config.KC_BOOTSTRAP_ADMIN_PASSWORD})});
 token=(await response.json()).access_token;if(!token)throw Error('Local management authentication failed');};
 await authenticate();
 const kc=async(path,method='GET',body)=>{const r=await fetch('http://localhost:8180/admin/realms/swoovr-staff-dev'+path,{method,headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});if(!r.ok)throw Error('Owned identity setup '+r.status+' '+path);return r.status===204||r.status===201?null:r.json()};
 const env={DOTNET_ENVIRONMENT:'Development',ASPNETCORE_ENVIRONMENT:'Development',ConnectionStrings__Swoovr:`Host=127.0.0.1;Port=5433;Database=${db};Username=swoovr;Password=${config.SWOOVR_DB_PASSWORD}`,Keycloak__BaseUrl:'http://localhost:8180',Keycloak__RequireHttpsMetadata:'false',Staff__LocalPasswords:'true',Beta__Enabled:'false',Phone__Required:'false',Retention__Worker:'false',Media__Screening__Worker:'false',Founders__Secrets__1:crypto.randomBytes(32).toString('hex'),
  // The temporary Admin client's sign-ins carry the one-time-code evidence that reveal and other MFA-gated steps check.
  Mfa__StaffClientId:clientId};
 const start=async(dll,cwd,port,extra={})=>{const log=await fs.open('/tmp/'+clientId+'-'+port+'.log','w',0o600);const c=spawn('dotnet',[dll],{cwd,env:{...process.env,...env,...extra,ASPNETCORE_URLS:'http://localhost:'+port},stdio:['ignore',log.fd,log.fd]});await log.close();children.push(c);for(let i=0;i<150;i++){try{if((await fetch('http://localhost:'+port+(port===15880?'/health/live':'/signed-out'))).ok)return;}catch{}await sleep(100)}throw Error('host readiness '+port)};
 try{
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='media'){
  ownedMedia=await fs.mkdtemp(require('node:os').tmpdir()+'/swoovr-intake-media-');await fs.chmod(ownedMedia,0o700);
  env.Media__Store='local';env.Media__Local__Path=ownedMedia;
 }
 await run('docker',['exec','swoovr-platform-postgres-1','psql','-p','5433','-U','swoovr','-d','postgres','-c','CREATE DATABASE '+db]);
 await run('dotnet',['src/Swoovr.Api/bin/Release/net10.0/Swoovr.Api.dll','migrate'],env);
 // Explicit disposable test policy; never restore the removed runtime Beta:Enabled bypass.
 await sql("UPDATE registration_availability SET beta_enabled=false,public_enabled=true,revision=revision+1 WHERE id=1");
 const base=(await kc('/clients?clientId=swoovr-admin-web'))[0],template=await kc('/clients/'+base.id);delete template.id;template.clientId=clientId;template.secret=secret;template.name='Owned admin design browser test';template.redirectUris=['http://localhost:15882/signin-oidc','http://localhost:15883/signin-oidc'];template.webOrigins=[];template.attributes={...template.attributes,'swoovr.owner':'admin-design-test'};
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='sessions') template.attributes['access.token.lifespan']='5';
 for(const mapper of template.protocolMappers??[])delete mapper.id;
 await kc('/clients','POST',template);clientUuid=(await kc('/clients?clientId='+clientId))[0].id;
 await kc('/users','POST',{username:email,email,firstName:'Fictional',lastName:'Staff',emailVerified:true,enabled:true,credentials:[{type:'password',value:password,temporary:false},...(otpSecret?[require('../auth/owned-support.cjs').otpCredential(otpSecret)]:[])]});userId=(await kc('/users?username='+email))[0].id;
 await start(root+'/src/Swoovr.Api/bin/Release/net10.0/Swoovr.Api.dll',root+'/src/Swoovr.Api',15880);
 const adminEnv={Keycloak__Authority:'http://localhost:8180/realms/swoovr-staff-dev',Keycloak__ClientId:clientId,Keycloak__ClientSecret:secret,Api__BaseUrl:'http://localhost:15880/'};
 await start(path.join(baselinePublish,'Swoovr.Admin.dll'),baselinePublish,15883,adminEnv);
 await start(path.join(currentPublish,'Swoovr.Admin.dll'),currentPublish,15882,adminEnv);
 const {chromium}=require(process.env.SWOOVR_PLAYWRIGHT_PATH||'/Applications/ChatGPT.app/Contents/Resources/cua_node/lib/node_modules/playwright');edge=await require(root+'/tests/auth/managed-edge.cjs').managedEdge(chromium);const context=await edge.browser.newContext({viewport:{width:1440,height:1000}}),page=await context.newPage();
 const login=async(port)=>{
  await page.goto('http://localhost:'+port+'/cases');
  if(await page.locator('#username').count()){
   await page.fill('#username',email);await page.fill('#password',password);await page.click('#kc-login');
   if(otpSecret){
    await page.waitForSelector('#otp');
    const{totp}=await import('../../scripts/auth/totp.mjs');
    while(Math.floor(Date.now()/30000)<=lastOtpStep)await sleep(250);
    lastOtpStep=Math.floor(Date.now()/30000);
    await page.fill('#otp',totp(otpSecret));await page.click('#kc-login');
   }
  }
  await page.waitForURL('http://localhost:'+port+'/cases');
 };
 await login(15882);
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='accounts') await require(scenario('accounts')).refused(page);
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='beta') await require(scenario('beta')).refused(page);
 // Local fixture authority only in the disposable database. Production permissions are untouched.
 const staffId=await sql(`SELECT id FROM accounts WHERE subject='${userId}'`);assert(staffId);
 await sql(`INSERT INTO role_grants (id,account_id,role,granted_at) VALUES ('${crypto.randomUUID()}','${staffId}','Admin',now())`);
 // Dense fictional case queue; no real member, evidence or private content is copied.
 for(let i=0;i<14;i++){const id=crypto.randomUUID(),caseId=crypto.randomUUID();await sql(`INSERT INTO accounts (id,issuer,subject,realm,email,status,is_root_admin,created_at,last_seen_at,delete_founder_token) VALUES ('${id}','http://localhost:8180/realms/swoovr-members-dev','design-fictional-${i}','Members','fictional.design.${i}@example.test','Active',false,now(),now(),false); INSERT INTO moderation_cases (id,subject_account_id,status,queue,priority,created_at,updated_at) VALUES ('${caseId}','${id}','Open','Support','${i%4===0?'Urgent':'Normal'}',now(),now())`)}
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='beta'){
  const member=await sql("SELECT id FROM accounts WHERE subject='design-fictional-0'");
  await sql(`INSERT INTO beta_enrolments(id,email,created_at,revoked_at,activated_at,account_id) SELECT gen_random_uuid(),CASE WHEN n=1 THEN 'fictional.design.0@example.test' ELSE 'fictional.paging.'||lpad(n::text,4,'0')||'@example.test' END,now()-n*interval '1 minute',CASE WHEN n=2 THEN now() END,CASE WHEN n=1 THEN now() END,CASE WHEN n=1 THEN '${member}'::uuid END FROM generate_series(1,1005) n`);
 }
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='media'){
  const account=await sql("SELECT id FROM accounts WHERE subject='design-fictional-0'");
  const bytes=await require('../media/synthetic-images.cjs').synthetic(page,{kind:'gradient',width:320,height:240,type:'image/jpeg',seed:941,label:'SAFE SYNTHETIC FIXTURE'});
  await fs.mkdir(path.join(ownedMedia,'quarantine'),{recursive:true});
  for(let i=0;i<3;i++){
   const media=crypto.randomUUID(),key='quarantine/'+media.replaceAll('-',''),hash=crypto.createHash('sha256').update(bytes).digest('hex');
   await fs.writeFile(path.join(ownedMedia,key),bytes,{mode:0o600});
   await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,screened_at,screener,policy_version,known_content_checked) VALUES('${media}','${account}','Uncertain','${key}',decode('${hash}','hex'),decode('${hash}','hex'),'image/jpeg',320,240,${bytes.length},now()+${i}*interval '1 second',1,now(),'synthetic-safe-fixture','fixture-only',true)`);
  }
  // D525 (Q208): one voice introduction waiting for staff (synthetic bytes in an MP4 box; never a real voice).
  const voice=crypto.randomUUID(),voiceKey='quarantine/'+voice.replaceAll('-',''),clip=Buffer.concat([Buffer.from([0,0,0,0x18]),Buffer.from('ftypM4A '),Buffer.alloc(12),Buffer.from('synthetic fixture audio')]),clipHash=crypto.createHash('sha256').update(clip).digest('hex');
  await fs.writeFile(path.join(ownedMedia,voiceKey),clip,{mode:0o600});
  await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,screened_at,screener,known_content_checked,purpose,signals) VALUES('${voice}','${account}','Uncertain','${voiceKey}',decode('${clipHash}','hex'),decode('${clipHash}','hex'),'audio/mp4',0,0,${clip.length},now()+10*interval '1 second',0,now(),'manual-review',false,'voice','{"reason":"voice-review","seconds":5}')`);
  // PR 870 review: a refused voice introduction under appeal, decided by another (fictional) staff account, so this Admin may decide it.
  const refused=crypto.randomUUID(),refusedKey='quarantine/'+refused.replaceAll('-',''),decider=await sql("SELECT id FROM accounts WHERE subject='design-fictional-1'"),decision=crypto.randomUUID();
  await fs.writeFile(path.join(ownedMedia,refusedKey),clip,{mode:0o600});
  await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,screened_at,screener,known_content_checked,purpose,signals,rejected_retain_until,reviewed_by,reviewed_at) VALUES('${refused}','${account}','Rejected','${refusedKey}',decode('${clipHash}','hex'),decode('${clipHash}','hex'),'audio/mp4',0,0,${clip.length},now()-interval '1 day',0,now()-interval '1 day','manual-review',false,'voice','{"reason":"voice-review","seconds":5}',now()+interval '29 days','${decider}',now()-interval '1 day')`);
  await sql(`INSERT INTO media_decision_records(id,media_id,account_id,actor_id,decision,code,at) VALUES('${decision}','${refused}','${account}','${decider}','reject','REJECT_OTHER',now()-interval '1 day'); INSERT INTO media_appeals(id,decision_id,media_id,account_id,text,submitted_at) VALUES(gen_random_uuid(),'${decision}','${refused}','${account}','Fictional appeal: it is only a hello.',now())`);
 }
 const out=process.env.SWOOVR_ADMIN_SCREENSHOTS||root+'/.local/admin-design-evidence';await fs.mkdir(out,{recursive:true});
 if(process.env.SWOOVR_ADMIN_BASELINE_PUBLISH){await login(15883);await page.reload();await page.screenshot({path:out+'/before-queue-1440.png',fullPage:true});
 await page.goto('http://localhost:15883/access');await page.screenshot({path:out+'/before-access-1440.png',fullPage:true});}
 await login(15882);await page.reload();await page.screenshot({path:out+'/after-queue-1440.png',fullPage:true});
 if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='accounts') await require(scenario('accounts')).found(page);
 else if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='sessions') await require(scenario('sessions'))({page,kc,userId});
 else if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='beta') await require(scenario('beta'))({page,base:'http://localhost:15882'});
 else if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='registration') await require(scenario('registration'))({page,base:'http://localhost:15882',sql,staffId});
 else if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='media') await require(scenario('media'))({page,base:'http://localhost:15882',sql});
 else if(process.env.SWOOVR_ADMIN_TEST_SCENARIO==='presentation') await require(scenario('presentation'))({page,base:'http://localhost:15882'});
 else await require(scenario('shell'))({page,base:'http://localhost:15882',out});
 if(process.env.SWOOVR_ADMIN_PREVIEW==='1'){
  const previewDir=await fs.mkdtemp(require('node:os').tmpdir()+'/swoovr-admin-preview-');await fs.chmod(previewDir,0o700);
  const fixture=path.join(previewDir,'fictional-staff.json');await fs.writeFile(fixture,JSON.stringify({url:'http://localhost:15882',email,password,fictional:true}),{mode:0o600});
  console.log('Preview ready: http://localhost:15882 ; fictional sign-in details in '+fixture+' . Ctrl+C cleans up owned resources.');
  await new Promise(resolve=>{process.once('SIGINT',resolve);process.once('SIGTERM',resolve)});await fs.rm(previewDir,{recursive:true,force:true});
 }
 await context.close();console.log('PASS: real Keycloak fictional staff session + disposable PostgreSQL/API + SSR browser redesign checks.');
 }finally{
 // An expired management session or failed browser shutdown must not skip other owned resources.
 const errors=[];
 const clean=async(label,action)=>{try{await action()}catch(error){errors.push(label+': '+error.message)}};
 await clean('browser',async()=>{if(edge)await edge.close()});
 for(const c of children.reverse())await clean('host '+c.pid,async()=>{
  if(c.exitCode!==null||c.signalCode!==null)return;
  const exited=new Promise(resolve=>c.once('exit',resolve));c.kill('SIGTERM');
  let timer;await Promise.race([exited,new Promise(resolve=>{timer=setTimeout(resolve,4000)})]);clearTimeout(timer);
  if(c.exitCode===null&&c.signalCode===null){c.kill('SIGKILL');await exited;}
 });
 await clean('management refresh',authenticate);
 if(userId)await clean('fictional staff',()=>kc('/users/'+userId,'DELETE'));
 if(clientUuid)await clean('temporary client',()=>kc('/clients/'+clientUuid,'DELETE'));
 await clean('database',()=>run('docker',['exec','swoovr-platform-postgres-1','psql','-p','5433','-U','swoovr','-d','postgres','-c','DROP DATABASE IF EXISTS '+db+' WITH (FORCE)']));
 if(ownedMedia)await clean('synthetic media directory',()=>fs.rm(ownedMedia,{recursive:true,force:true}));
 if(errors.length)throw Error('Owned resource cleanup incomplete: '+errors.join('; '));
 console.log('CLEANUP: owned hosts, browser, database, temporary client and fictional staff removed.');
 }
})().catch(e=>{console.error(e);process.exitCode=1});
